# ADR-002：解体老 `VisionCore`，建立无静态状态的纯 C# 内核与树形流程引擎

- 状态：已接受（Accepted）
- 日期：2026-12-30
- 关联：[AGENTS.md](../../AGENTS.md)、[路线图与阶段验收标准](../00-路线图与阶段验收标准.md)、[ADR-001](ADR-001-wpf-halcon-canvas.md)、[ADR-003](ADR-003-json-project-format.md)、[ADR-006](ADR-006-offline-migrator.md)、[GLOSSARY.md](../../GLOSSARY.md)

老 `VisionCore`（19,103 行）混杂 WinForms 窗体基类 `FormBase`、14 个编辑器控件、`Func.cs` 内 10+ 处 `MessageBox.Show`、`Sol.mSol` 等 15+ 个静态全局字段、按中文模块名 `StartsWith("如果"/"否则"/"结束")` 驱动的流程控制，以及 115 处 `catch`（其中 22 处完全空吞）。它在类型、线程与测试三个层面都无法支撑纯 WPF、多工站并行与无界面运行，因此不在旧代码上打补丁，而是按分层边界重铸纯 C# 内核。

## 决策

用 5 个无界面纯 C# 工程替代 `VisionCore` / `RexConst` / `RexView` / `RexControl` 的运行时职责，并以 `Veyora.Tests` 作为质量护栏（10 工程全貌与依赖方向见 [AGENTS.md](../../AGENTS.md) 与 [README.md](../../README.md)）：

- **`Veyora.Core`（零依赖）**：几何基元、`RoiShape`、`OperationResult<T>`、诊断日志接口、配方/配置契约；不引用 HALCON、WPF 或任何 UI 库。
- **`Veyora.Halcon`（纯 C# 算法层）**：HALCON 18.11 封装、核心视觉算法实现、非托管句柄守卫、无界面叠加图渲染。**核心视觉算子共 10 个**：`Camera`、`Matching`、`PositionCorrection`、`MeasureCircle`、`BuildPp`、`CreateROI`、`LumaCheck`、`ScrewResult`（仅单孔判定）、`MeasureCalib`、`CalibCoord`；其中 `Camera` 采图算子通过 `Veyora.Devices` 的 `ICameraDevice` 取图，其余算法算子在 `Veyora.Halcon` 实现。异常不得弹窗，一律转化为 `OperationResult<T>` 向上返回。
- **`Veyora.Flow`（流程引擎）**：树形 AST**流程树**、**强类型数据总线**、异步可取消调度、`.rvproj.json` 工程读写（见 [ADR-003](ADR-003-json-project-format.md)）。
  - `IF / IFElse / IFEnd` 收敛为内置**条件块** `ConditionBlock`（`If / Else` 分支，强类型数值比较），`IFEnd` 节点不再存在。
  - `For / ForEnd` 收敛为内置**循环块** `LoopBlock`；`VarDefine / VarSet` 收敛为流程级**变量表** `VariableTable`；`Goto / Lable` 等非结构化跳转不进入新引擎。
  - 流程执行器必须检查每个节点的 `OperationResult`，禁止重现旧 `RunCycle` 忽略 `RunObj()` 返回值导致断流的缺陷。
- **`Veyora.Devices`（设备与通信抽象）**：相机 `ICameraDevice`（海康 / Basler / 离线回放）与工站通信 `IStationComms`（PLC / 扫码枪 / 电批 / MES），统一负责重连、超时与错误语义；去除旧 `CamerasBase` / `Log` / `RIni` 对 `System.Windows.Forms.Application.StartupPath` 与 WinForms 控件的依赖，统一改用 `AppDomain.CurrentDomain.BaseDirectory` 与结构化日志事件流。
- **`Veyora.Station6418.Domain`（6418 业务域）**：单孔检测编排 `PartInspectionOrchestrator`、多产品配方 `PartRecipe`、外圈示教、双件载具隔离与 54 孔批处理、SQLite 追溯归档、Welford 统计与导出、只读 `LegacyRvMigrator` 的迁移映射逻辑。**迁移器工程归属已由 [ADR-006](ADR-006-offline-migrator.md) 修订**：不放入 Domain，而独立为 `tools/Veyora.LegacyRvMigrator` 离线工具，仅测试工程可引用其纯映射逻辑，不进入产品发布。旧 `Plugin.ScrewResult` 反向硬引用 5 个插件、跨层访问 `Sol.mSol.mProjList` 并临时篡改上游模块参数的做法彻底废弃：编排服务只通过只读参数上下文驱动单孔流水线。
- **实例化与失败语义**：流程会话、配方、数据总线、设备会话、日志等运行上下文全部依赖注入、按实例持有；禁止 `public static` 可变字段与静态事件；禁止空 `catch {}`；严格区分业务 NG、算法失败、用户取消（`OperationCanceledException`）与设备故障；失败以结构化结果或带上下文异常显式向上传播。
- **算子与编辑器解耦**：算子只实现纯 C# 契约 `IVisionOperator`；WPF **参数视图**通过 `IOperatorEditorFactory` 仅在 WPF 宿主注册；`Core` / `Halcon` / `Flow` / `Devices` / `Station6418.Domain` / `Mcp` 零 WPF 引用。

## 考虑过的替代方案

- **在旧 `VisionCore` 上渐进打补丁**：`FormBase` 被外部 59 个插件文件继承，`Sol.mSol`、`BinaryFormatter` 对象图与中文名流程控制贯穿全仓，任何拆分都会破坏旧编译与旧 `.RV` 反序列化；否决。
- **保留 `Sol.mSol` 静态全局状态，仅抽接口包装**：全局可变状态仍会让并行测试、双工站实例与热重载互相污染，也无法在无界面子进程中安全运行；否决。
- **保留平铺插件链，仅把中文模块名换成枚举**：仍缺结构化分支/循环语义，树形编辑器、耗时归因与静态分析都难实现；否决，改用树形 AST 流程。

## 后果

- 内核可独立单测、无界面运行；`Veyora.Station6418.Wpf` 的**独立检测进程**、`Veyora.Mcp` 与 `Veyora.Tests` 共用同一套内核，不再各自维护逻辑。
- 需同步重写流程执行器、数据总线与参数上下文；旧 `.RV` 中的平铺 `IF/IFElse/IFEnd`、`For/ForEnd` 与变量节点由 `LegacyRvMigrator` 还原为新的**流程树**结构（见 [ADR-003](ADR-003-json-project-format.md)；迁移器物理边界见 [ADR-006](ADR-006-offline-migrator.md)）。
- Phase 1 验收以老程序**黄金真值**为裁判：全量无界面回归误差 `< 1e-6`，`Test-Offline(85)`、`Test-Boundaries(232)`、`Test-Flows`、`Test-Carrier54` 全部 0 失败；60 轮连续运行 HALCON 非托管内存平稳；全仓零 WinForms、零 `Sol.mSol`、零 `MessageBox`、零空 `catch`（见[路线图](../00-路线图与阶段验收标准.md)）。
