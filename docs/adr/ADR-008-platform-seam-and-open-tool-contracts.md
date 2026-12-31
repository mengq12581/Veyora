# ADR-008：平台 Seam 解耦与开放工具契约

- 状态：已接受（Accepted）
- 日期：2027-01-01
- 关联：[AGENTS.md](../../AGENTS.md)、[README.md](../../README.md)、[路线图与阶段验收标准](../00-路线图与阶段验收标准.md)、[ADR-002](ADR-002-clean-core-and-flow-engine.md)、[ADR-003](ADR-003-json-project-format.md)、[ADR-007](ADR-007-pure-wpf-canvas-without-hcanvas.md)、[GLOSSARY.md](../../GLOSSARY.md)

负责人确认第三阶段验收通过，路线调整为“短期 B（通用低代码视觉平台）+ 长期 C（可拖拽组态生产界面）”，6418 优先落地。B-0 要求消除通用平台被迫依赖 6418 域的三处 Seam 错位：9 个零 6418 耦合的通用视觉处理器寄宿在 `Station6418.Domain`、`Veyora.Flow` 以封闭 `NodeType` 枚举和静态 `switch` 绑定参数导致无法承载二开工具、`.rvproj.json` 锁定 `schemaVersion == 1` 且缺少开放工具标识与扩展槽。本决策在保留既有 Phase 0–3 成果与 6418 零回退的前提下完成平台化解耦，并为 C 阶段仅预留必要数据边界。

## 决策

1. **新增纯 C# 平台装配工程 `Veyora.Platform`**
   - 仅引用 `Core` / `Halcon` / `Flow` / `Devices` 与 `lib/halcon18`，零 WPF、零 6418 领域引用。
   - 承接 9 个通用处理器（`Camera`、`Matching`、`PositionCorrection`、`MeasureCircle`、`CreateRoi`、`LumaCheck`、`MeasureCalib`、`CalibCoord`、`AffineTransform`）、通用端口/错误码/环境键、`PlatformFlowHelpers`、`PlatformFlowDependencies` 与 `PlatformToolRegistry`。
   - `Veyora.Station6418.Domain` 改为引用 `Veyora.Platform`，仅保留 6418 业务域、`ScrewResultNodeHandler` 与扩展模块 `Station6418ToolPackage`；`StationFlowRegistry.Create` 保留兼容门面（平台注册 + 6418 模块注册），并复用平台已解析的测圆服务实例，保持测圆与判定的单实例共享语义。
   - 生产工程由 9 个增至 10 个，基础工程由 10 个增至 11 个（新增 `Veyora.Platform`，另含 `Veyora.Tests`）。

2. **`Veyora.Flow` 开放稳定工具标识与统一模块注册**
   - 以开放字符串 `ToolTypeId`（`ToolTypeIds` 提供 15 个内建通用常量与 v1 兼容文本表）取代封闭 `NodeType` 枚举；`ScrewResult` 退化为外部扩展注册的 `ToolTypeId = "ScrewResult"`，不再内建在通用参数绑定中。
   - `IFlowNodeHandler.ToolTypeId`、`IFlowNodeHandlerRegistry.TryGetHandler(string, ...)`、`NodeExecutionReport.ToolTypeId` 按稳定字符串索引；重复注册拒绝。
   - 新增工具元数据与扩展契约：`VisionToolDescriptor`（分类/显示名/别名/输入输出 `PortDescriptor` 与 `ToolPortValueKind`/默认参数工厂）、`IToolParameterBinder` + `ToolParameterBinderRegistry`、`IOperatorEditorFactory` + `OperatorEditorFactoryRegistry`、`IVisionToolModule`。描述端口必须与处理器实际发布端口一致（含条件输出），默认参数模板必须可被对应绑定器实际识别并生效。
   - 所有扩展（包括 6418 领域扩展 `Station6418ToolPackage`）均实现 `IVisionToolModule` 并通过 `PlatformToolRegistry.RegisterModule` 统一注册；`RegisterTool`/`RegisterModule` 先完成全部空值、标识、归属与冲突校验再提交，失败不留半注册状态。
   - 编辑器工厂以 `object` 传递宿主编辑器对象，内核与平台不引用任何 WPF/WinForms 类型。
   - 未注册工具诊断显式化：参数绑定返回 `PARAM_UNKNOWN_TOOL`（含节点名与工具标识），流程执行返回 `FLOW_HANDLER_MISSING`。

3. **`.rvproj.json` v2 与 v1 严格只读迁移**
   - `schemaVersion = 2`：节点字段由 `Kind` 改为 `ToolTypeId`；顶层新增可选 `metadata`、`cameras`、`calibrations`、`extensions`（未知扩展键透传保留并按 Ordinal 键序确定性输出）与 `hmi`（C 阶段预留数据边界）。
   - `cameras` / `calibrations` 校验非空元素、非空白 `Id` 与 `Id` 唯一；非法输入在读写两侧均拒绝。
   - v1 读取保持严格：`Kind` 必须为原 16 种文本之一（含 `ScrewResult`），拒绝数字、未知类型、额外字段、重复字段、非法模型路径与未知版本；读取迁移为 v2 内存模型，**读取与运行不修改 v1 原件**，保存 v1 来源工程时以 v2 另存至目标文件，不得回写 5 份基线旧工程。
   - 确定性输出与原子保存：`ProjectJson.WriteFile` 先完整校验并生成文本，再以同目录临时文件落盘刷新（`Flush(true)`）后原子替换；校验失败不触碰原件；替换失败保持原件字节不变；清理临时文件异常不得遮蔽原始失败，不遗留临时文件。
   - 未知工具（v2 合法标识但未注册）可无损读取、往返并保留扩展 key，运行时给出明确诊断。

4. **解除 `Studio` 与 `Mcp` 对 6418 域的强制依赖**
   - `Veyora.Studio.Wpf.csproj` 与 `Veyora.Mcp.csproj` 改为引用 `Veyora.Platform`，不再引用 `Veyora.Station6418.Domain`；6418 扩展由组合根按需装配。
   - 依赖守门由固定工程数断言替换为有效依赖边界验证：逐工程校验引用白名单、`Platform` 零 WPF/零 6418、`Studio`/`Mcp` 不引用 6418 域，保留禁用词扫描。

5. **长期 C 仅预留必要数据边界**
   - 保留 v2 顶层 `extensions` / `hmi` 透传数据边界、平台统一只读端口视图（`TypedDataBus.GetPortNames`）与无界面工具契约；不提前实现组态设计器、控件树/坐标网格、双向绑定引擎或通用组态运行时。

6. **回归与验证纪律**
   - 无 6418 扩展离线方案可注册、保存、重开并运行（含 `Camera → MeasureCircle → LumaCheck → DataCompute → Condition` 与外部 `Sample.MockCustomTool` 模块）；5 份旧工程、152 孔黄金精度、232 边界、54 孔隔离与既有产线流程保持 0 失败。
   - 句柄统计测试不放宽阈值；每轮 CSV/TRX 证据按运行 ID 独立保存，不覆盖首轮或历史轮次。

## 考虑过的替代方案

- **保留 9 个处理器在 `Station6418.Domain`，仅做类型转发**：平台与 UI 仍被迫依赖 6418 域，无法在无扩展包下独立离线运行；否决。
- **在 `Veyora.Flow` 中新增字符串属性同时保留 `NodeType` 枚举**：封闭枚举与静态 `switch` 仍阻断外部工具注册，且形成双源真相；否决。
- **将 9 个处理器并入 `Veyora.Flow`**：会把 HALCON/Devices 依赖拉入流程内核，破坏 `Flow` 只依赖 `Core` 的洁净边界；否决。
- **维持 `schemaVersion = 1` 并在节点中直接塞任意字符串**：`MissingMemberHandling.Error` 与版本契约无法表达扩展段，也违背“版本化新格式、迁移与往返”；否决。
- **把 `Studio`/`Mcp` 留在 `Station6418.Domain` 引用上，B 阶段再拆**：与 B-0 “解除强依赖”目标冲突；否决。

## 后果

- 工程清单与依赖方向已同步 [`AGENTS.md`](../../AGENTS.md)、[`README.md`](../../README.md) 与 [路线图](../00-路线图与阶段验收标准.md)。
- 既有 v1 `.rvproj.json` 可零修改读取与运行；保存迁移后工程以 v2 输出到目标文件（含 `ToolTypeId` 与 `schemaVersion: 2`），5 份基线旧工程原件保持不变。
- 6418 判定由 `Station6418ToolPackage` 作为 `IVisionToolModule` 统一注册，`StationFlowRegistry.Create` 外部调用零破坏；152 孔与 232 边界回归保持 0 失败。
- 外部二开工具通过 `IVisionToolModule` / `IToolParameterBinder` / `IOperatorEditorFactory` 注册，无需修改内核；独立 DLL 加载隔离与 WPF 参数视图实现留待 B-2/B-3。
- B-1 布局方案尚待负责人调整，本决策不启动 B-1、不固化布局。
