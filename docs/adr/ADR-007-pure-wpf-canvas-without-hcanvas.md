# ADR-007：以纯 WPF `WriteableBitmap` + 托管 `DrawingContext` 矢量引擎替代 `HSmartWindowControlWPF`（无 `hcanvas.dll` 画布方案）

- 状态：已接受（Accepted）；修订 [ADR-001](ADR-001-wpf-halcon-canvas.md) 的画布基座与 ROI 交互实现
- 日期：2026-12-31
- 关联：[ADR-001](ADR-001-wpf-halcon-canvas.md)、[ADR-005](ADR-005-native-wpf-theme-and-dual-repo.md)、[AGENTS.md](../../AGENTS.md)、[路线图与阶段验收标准](../00-路线图与阶段验收标准.md)、[GLOSSARY.md](../../GLOSSARY.md)

Phase 2 实机真窗体测试实证：老仓 `E:\jst\6418` 与本机均无 HALCON 18.11 的 `hcanvas.dll`（只有 `Vision.dll` + `Visiondotnet.dll`）。缺少 `hcanvas.dll` 时，`HSmartWindowControlWPF` 会退化为旧 Win32 窗口并报 `#5190`/`#5123`，使 [ADR-001](ADR-001-wpf-halcon-canvas.md) 依赖该控件的纯 WPF 画布无法在现场机与当前开发机稳定运行。因此画布基座改为完全脱离 `hcanvas.dll` 的纯 WPF 实现。

## 决策

`VisionCanvasControl` 内部改用 **100% 纯 WPF `WriteableBitmap`（直读 HALCON 18.11 `HImage` 像素 + 显示副本 `FullDomain()` 展开）+ 纯托管 WPF `DrawingContext` 矢量 6-ROI 交互与叠加层引擎**（覆盖圆、环带、矩形1、矩形2、线、点 6 种 `RoiShape`，以及中心十字、分析标注、非阻塞掩膜笔刷、半透明浮层工具条与像素灰度状态条）：

- 像素通路：`HalconImageBitmapConverter` 通过 `GetImagePointer1` / `GetImagePointer3` 直接读取 `HImage` 像素并写入冻结的 `WriteableBitmap`；降域/旋转图先以 `FullDomain()` 展开显示副本再转位图，保证完整域显示；掩膜 `HRegion` 经 `GetRegionRuns` 转为半透明叠加位图。全过程不创建 Win32 HWND，不调用 `hcanvas.dll`。
- 交互通路：`CanvasViewportTransform` 统一图像像素与 DIP 亚像素映射（兼容 100% / 125% / 150% DPI），`RoiOverlayController` / `CanvasInteractionController` / `BrushMaskController` 以纯托管状态机实现 ROI 创建、选中、拖拽、缩放与非阻塞掩膜涂抹，由 `CanvasDrawingSurface.OnRender` 的 `DrawingContext` 单通路矢量绘制全部底图、叠加层与交互手柄。
- 对外契约：`VisionCanvasControl` 的依赖属性、命令（`FitCommand` / `Zoom1To1Command` 等）、事件、公开方法、交互模式枚举与控件类型保持 **100% 不变**，上层 XAML 与绑定零改动；`Veyora.Wpf.Common` 仍只引用 `Core` / `Halcon` 与 `CommunityToolkit.Mvvm`，不新增第三方 UI 库。
- 保留 [ADR-001](ADR-001-wpf-halcon-canvas.md) 的其余工程约束：高 DPI 误差 `<= 1 px`、70 ms 帧合并节流与首帧未初始化缓存、切图/卸载四步清理、`HImage` 所有权与释放、`CanvasInteractionMode` 互斥、非阻塞掩膜笔刷。

## 考虑过的替代方案

- **保留 `HSmartWindowControlWPF` 并随包补齐 `hcanvas.dll`**：老仓与本机均无该文件，无法在可信来源取得并验证 HALCON 18.11 配套版本；把它留给现场部署等于持续承担缺失即退化并报 `#5190`/`#5123` 的风险；否决。
- **回退 `WindowsFormsHost` / `HWindowControlWPF`**：违反 W2 100% 纯 WPF 硬约束，并重新引入 Airspace 遮挡、高 DPI 偏移与焦点问题；否决。
- **让 `HSmartWindowControlWPF` 在缺 `hcanvas.dll` 时以退化 Win32 窗口运行**：已实测报 `#5190`/`#5123`，且半透明浮层工具条无法叠加；否决。

## 后果

- 彻底消除 `hcanvas.dll` 现场部署缺失风险与 `HDrawingObject` 非托管回调被 GC 回收导致的 `AccessViolationException` 崩溃风险（ADR-001 中回调强引用保活条款由纯托管引擎取代）；零 WinForms、零 `WindowsFormsHost`、零 Airspace 遮挡。
- 原生 HALCON 窗口缩放/平移/矩形 ROI 交互不再可用，改由 `CanvasViewportTransform` 与托管控制器承担；`HImage` / `HRegion` 的创建、持有与释放责任边界保持原样。
- 已通过 Phase 2 全部实测门禁：18 点多 DPI 最大误差 `0.537534 px`（100% / 125% / 150% 全部命中）、34/34 旋转降域图非黑屏、50 轮 ROI 与 100 帧切图进程句柄下降 5、`ActiveGuards == 0`、100 次深浅主题切换字典恒定且 GDI/USER 零增量。
