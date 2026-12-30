# ADR-001：采用 HALCON 18.11 原生 `HSmartWindowControlWPF` 构建纯 WPF 视觉画布与 ROI 引擎

> **修订说明（2026-12-31）**：Phase 2 实机真窗体测试实证，老仓 `E:\jst\6418` 与本机均无 HALCON 18.11 的 `hcanvas.dll`（仅 `Vision.dll` + `Visiondotnet.dll`），缺该文件时 `HSmartWindowControlWPF` 退化为旧 Win32 窗口并报 `#5190`/`#5123`。画布基座与 ROI 交互实现已由 [ADR-007](ADR-007-pure-wpf-canvas-without-hcanvas.md) 修订为 100% 纯 WPF `WriteableBitmap` + 托管 WPF `DrawingContext` 矢量 6-ROI 引擎，对外公开契约保持 100% 不变；下文涉及 `HSmartWindowControlWPF` / `HDrawingObject` 基座与回调保活的条款由 ADR-007 取代，其余工程约束继续有效。

- 状态：已接受（Accepted）；画布基座与 ROI 交互实现已由 [ADR-007](ADR-007-pure-wpf-canvas-without-hcanvas.md) 修订
- 日期：2026-12-30
- 关联：[AGENTS.md](../../AGENTS.md)、[路线图与阶段验收标准](../00-路线图与阶段验收标准.md)、[GLOSSARY.md](../../GLOSSARY.md)

W2 路线要求 100% 纯 WPF、零 WinForms 残余，而老 `RexView` 基于 WinForms `HWindowControl`，若用 `WindowsFormsHost` 嵌入会引入 WPF Airspace 遮挡、高 DPI 坐标错乱与焦点错乱。经对仓库内 `Visiondotnet.dll 18.11.0.1` 反射与 STA 实测，该程序集已原生内置 `HSmartWindowControlWPF`（WPF `ItemsControl` + `WriteableBitmap` 离屏渲染，无 Win32 宿主）与交互对象 `HDrawingObject`。因此 Veyora 在 `Veyora.Wpf.Common` 以 `HSmartWindowControlWPF` + `HDrawingObject` 自研 `VisionCanvasControl`（**视觉画布**），全面替代 `RexView` / `HWindow_HE` / `HWindow_fit`，视觉库锚定 HALCON 18.11（不升级、不混用本机 HALCON 24.05）。

## 决策

- **画布基座**：`VisionCanvasControl` 使用原生 `HSmartWindowControlWPF` 与 `HDrawingObject`；禁止 `HWindowControlWPF`（内部为 `HwndHost`，走 Win32 HWND）与 `WindowsFormsHost`。
- **ROI 契约**：ROI 领域模型 `RoiShape` 沉入 `Veyora.Core`，覆盖圆、线、矩形1、矩形2、点；`Veyora.Wpf.Common` 的 `RoiOverlayController` 把 `RoiShape` 与 `HDrawingObject` 双向绑定。算子只接收 `RoiShape`，不引用任何控件库类型，消除老 `Func.cs` 把 `RexView.ROI` 作为算法入参的依赖倒挂。
- **显示与资源**：`Veyora.Halcon` 提供无界面叠加图渲染，生成不可变 `VisionFrameSnapshot`（独立 `HImage` + 几何叠加描述符 + 文本标注）；画布只消费快照，并在切图、卸载时释放其持有的 `HImage` / `HRegion` / `HDrawingObject`。
- **交互复用**：缩放、平移、自适应、1:1 复用控件原生 `HZoomContent`、`HMoveContent`、`SetFullImagePart`，并暴露 `FitCommand` / `Zoom1To1Command`；鼠标像素坐标与灰度值订阅 `HMouseMove` 读取 `HMouseEventArgsWPF.Row / Column`，严禁手算 WPF DPI 比例；右键菜单与工具条改为纯 WPF `ContextMenu` 与半透明叠加浮层。
- **非阻塞掩膜笔刷**：废弃旧 `while (hv_Button != 4) { Application.DoEvents(); }` 阻塞循环，改为事件驱动（`MouseLeftButtonDown/Move/Up`）+ 临时锁定画布平移，生成 `HRegion` 掩膜。
- **交互互斥**：以 `CanvasInteractionMode`（`PanZoom` / `EditRoi` / `BrushMask`）状态机互斥控制 `HMoveContent` 与 `HDrawingObjectsModifier`，拖拽 ROI 或涂抹掩膜时底图不跟随移动。
- **淘汰独立图像显示**：`Plugin.ShowImage` 不再纳入首期；画布直接绑定任意流程节点的输出帧快照（见 [ADR-004](ADR-004-plugin-scope-tier1.md)）。

## 考虑过的替代方案

- **`HWindowControlWPF`（HwndHost）**：内部是 Win32 HWND，WPF 浮层仍会被画布遮挡，缩放/平移/ROI 需全部手写，高 DPI 易偏移；不采用。
- **`WindowsFormsHost` 嵌入旧 `HWindow_HE`**：违反 W2 纯 WPF 硬约束，延续 `RexView`（11,844 行）遗留债与焦点、DPI 问题；禁止。
- **改用本机 HALCON 24.05**：6418 产线基线与授权绑定仓库内 18.11 程序集，换版本引入授权与二进制摩擦；不采用。

## 后果

- 画布无 Win32 宿主与 Airspace 遮挡，可自由叠加浮层工具条、中心十字、圆角、Popup 与阴影，并与深浅色工业主题统一。
- 必须在 Phase 2 落实并验收的工程约束：
  1. **高 DPI**：100% / 125% / 150% 下坐标命中误差 `<= 1 px`；`Loaded` 与 `SizeChanged` 防抖后触发 `SetFullImagePart`；降域图（如 `PositionCorrection` 旋转图）完整域适配，34/34 非黑屏。
  2. **回调保活**：`DrawingObjectBinding` 强引用持有全部 `HDrawingObjectCallback` 委托，防止 GC 回收导致 `AccessViolationException`；`Detach` / `Unloaded` / `Dispose` 按序执行 `DetachDrawingObjectFromWindow` → `Dispose`。
  3. **渲染节流**：60–80 ms UI 帧合并，只渲染最新帧；单帧内合并叠加集合后一次性刷新，避免 54 孔高频推送掉帧。
  4. **未加载缓存**：控件未 `Loaded`（`HalconID == IntPtr.Zero`）时缓存 `PendingFrame`，`HInitWindow` 后自动补绘首帧。
  5. **句柄与内存**：100 次切图后非托管句柄增量 `<= 5`；ROI 创建/拖拽/删除 50 次无崩溃；纳入长稳与内存门禁（见[路线图](../00-路线图与阶段验收标准.md) Phase 2）。
