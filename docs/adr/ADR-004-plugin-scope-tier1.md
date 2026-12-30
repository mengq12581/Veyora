# ADR-004：60 插件精准瘦身，锁定档位 1（精简实用档）范围与服务升格

- 状态：已接受（Accepted）
- 日期：2026-12-30
- 关联：[AGENTS.md](../../AGENTS.md)、[路线图与阶段验收标准](../00-路线图与阶段验收标准.md)、[ADR-002](ADR-002-clean-core-and-flow-engine.md)、[ADR-003](ADR-003-json-project-format.md)、[GLOSSARY.md](../../GLOSSARY.md)

老 `RexVision.sln` 共 78 个条目（64 个 C# 工程 + 14 个 Solution Folder），`04 Plugin` 磁盘实际有 60 个 `.csproj` 工程，其中 6 个是未入解决方案、仍停留在 .NET Framework 4.5.2 的僵尸工程；全部 5 份 6418 实产/模拟 `.RV` 工程只使用了同一组 10 个插件。同时，旧架构把通讯、存图、批处理、文件夹分组硬塞成视觉插件，带来 `SaveImage` 误删根目录、`SendData` 忽略发送失败、`Script` 静默假成功等 P0 缺陷，因此按 6418 真实边界精准瘦身。

## 决策

60 个插件按 A / B / C 三类处置（13 + 16 + 31 = 60，与磁盘 `.csproj` 总数一致无遗漏），功能范围锁定 **档位 1（精简实用档）**：

### 1. A 类：6418 核心必留 13 项

| 原插件 | 处置 |
|---|---|
| `Plugin.Camera` | 核心算子 1：基于 `ICameraDevice` 的采图节点（相机 / 离线文件与目录回放分 tab） |
| `Plugin.Matching` | 核心算子 2：HALCON 模板训练/匹配 + 纯 WPF 掩膜绘制 |
| `Plugin.PositionCorrection` | 核心算子 3：保留坐标系链接与外圈精对齐双模式，确保降域图显示无黑屏 |
| `Plugin.MeasureCircle` | 核心算子 4：纯 HALCON 卡尺测圆，输出强类型 `CircleMeasurementResult`（含 `NoFit` 原因与有效点数） |
| `Plugin.BuildPp` | 核心算子 5：纯几何算子，输出强类型 `Distance`、`DeltaX`、`DeltaY`、`Angle` |
| `plugin.CreateROI` | 核心算子 6：圆/环带/矩形区域构造算子，支持中心点链接 |
| `Plugin.LumaCheck` | 核心算子 7：输出强类型 `Mean / Max / Min / ValidArea`，支撑黑/银钉区分 |
| `Plugin.IF` / `Plugin.IFElse` / `Plugin.IFEnd` | **收敛为 `Veyora.Flow` 内置 `ConditionBlock`**（`If / Else` 树形分支，强类型数值比较）；不再作为独立算子，`IFEnd` 仅由迁移器还原 |
| `Plugin.ScrewResult` | 单孔判定保留为核心算子 10；**批处理、多产品配方、外圈示教升格为 `Veyora.Station6418.Domain` 领域服务**（`PartInspectionOrchestrator`），不再反向引用其它插件、不再篡改上游模块参数 |
| `Plugin.MeasureCalib` | 核心算子 8：测量标定算子 + 纯 WPF 标定向导 |
| `Plugin.CalibCoord`（`NPointCal`） | 核心算子 9：九点标定矩阵拟合算子 + 纯 WPF 标定表（按面独立保存） |

> 13 项去掉 `IF / IFElse / IFEnd` 后，实际核心视觉算子为 **10 个**：`Camera`、`Matching`、`PositionCorrection`、`MeasureCircle`、`BuildPp`、`CreateROI`、`LumaCheck`、`ScrewResult`（单孔判定）、`MeasureCalib`、`CalibCoord`。

### 2. B 类：16 个通用能力（按档位 1 处置）

- **首期纳入（7 个插件 / 4 类能力）**：
  - `仿射变换`（`Plugin.Coordinate` / `Plugin.AffineTrans`）：与**九点标定**配套，把像素坐标换算为机械目标坐标；
  - `数据计算`（`Plugin.DataCompute`）：重铸为强类型数值公式算子，替代旧 String/Line 输出；
  - `延时`（`Plugin.Delay`）：极简异步 `Task.Delay(ms, ct)` 节点；
  - `循环 + 变量`（`Plugin.For` / `Plugin.ForEnd` / `Plugin.VarDefine` / `Plugin.VarSet`）：收敛为 `Veyora.Flow` 内置 `LoopBlock` 与 `VariableTable`，不再作为平铺插件。
- **升格为独立后台正规服务（4 个插件 / 2 类服务）**：
  - `通信收发`（`Plugin.SendData` / `Plugin.ReadData` / `Plugin.ReadCmd`）→ `Veyora.Devices` 的 `IStationComms`，统一管理 PLC / 扫码枪 / 电批 / MES 协议、重试与断线重连，修复发送失败被忽略的 P0 缺陷，不在视觉流程里拼裸字符串；
  - `存图/追溯归档`（`plugin.SaveImage`）→ `Veyora.Station6418.Domain` 统一归档服务（原图 PNG、标注预览 JPG、逐孔 `result.json`、SQLite 索引），修复 `RemovImage` 误删根目录的 P0 缺陷。
- **首期不做（二期按需，5 个插件）**：
  - `畸变标定`（`Plugin.DistortionCalib`）：现场大视野镜头存在明显畸变时再补；
  - `直线测量`（`Plugin.MeasureLine`）：现场改用直边建基准时再补；
  - `拟合圆形`（`Plugin.FitCircle`）：卡尺测圆不足以应对残缺边时再补；
  - `C# 脚本编辑器`（`Plugin.Script`）：避免引入 WinForms `ScintillaNET`；二期若确需，用纯 WPF `AvalonEdit` + Roslyn 重做；
  - `独立图像显示`（`Plugin.ShowImage`）：**视觉画布**直接绑定任意节点输出帧快照，无需单独显示算子。

### 3. C 类：31 个老开源冗余插件直接剥离归档

不在新仓重建，不复制其代码或依赖进 Veyora：

- **C1 未入解决方案的 .NET 4.5.2 僵尸工程（6 个）**：`Plugin.CalibCoords`、`Plugin.CoordLine`、`Plugin.FindCircle`、`Plugin.FindLine`、`Plugin.FindVertices`、`Plugin.FitPoint`（内含重复 `Plugin.FitLine.csproj`）。
- **C2 6418 不需要的几何/视觉识别插件（13 个）**：`Plugin.LinesDistance`、`Plugin.MeasureEllipse`、`Plugin.MeasureRectangle1`（`MeasureRect`）、`Plugin.BuildLc`、`Plugin.BuildLl`、`Plugin.BuildPl`（`BuildPL`）、`Plugin.FitLine`、`Plugin.EdgeFinder`、`Plugin.BarCord`（`BarCorde`）、`Plugin.Cord2D`（`Corde2D`）、`Plugin.OCR`、`Plugin.ColorRecognition`、`Plugin.RobotControl`。
- **C3 老开源平台冗余变量/队列/非结构化控制/伪装分组插件（12 个）**：`Plugin.CreateText`、`Plugin.SplitText`（`GetString`）、`Plugin.QueueClear`、`Plugin.QueueIn`、`Plugin.QueueOut`、`Plugin.Goto`、`Plugin.Lable`、`Plugin.RunProj`、`Plugin.DataSave`、`Plugin.DataShow`、`Plugin.Folder`、`Plugin.FolderEnd`。

### 4. 范围治理

- 首期排除项（`畸变标定`、`直线测量`、`拟合圆形`、`C# 脚本编辑器`、`独立图像显示`）与 31 个 C 类插件不得在实施中“顺手加回”；确需恢复时必须先写新 ADR，并按新架构重铸，禁止搬运旧插件代码。
- 老仓 `E:\jst\6418` 中的旧插件保持只读，仅作算法与行为对照。

## 考虑过的替代方案

- **档位 2（最小 6418 极速档）**：只做 A 类 13 项 + 后台存图/通信框架，B 类其余全部延后；否决——`仿射变换` 与九点标定强配套，数据计算、延时、循环与变量是流程编排刚需，缺省会导致首期流程写不出来。
- **档位 3（通用扩张档）**：把 `畸变标定`、`直线测量`、`拟合圆形` 一并纳入首期；否决——拉长工期且 6418 当前工艺无真实需求。
- **保留全部 60 个插件**：约 75% 为 6418 从未使用的冗余，并携带 P0 缺陷与 WinForms 依赖；否决。

## 后果

- 首期重铸工作量压缩约 75%，精力集中在 10 个核心视觉算子、流程引擎与两端操作体验。
- 通信与归档不再受视觉流程阻塞或污染；`SendData` 忽略失败、`SaveImage` 误删根目录、`Script` 静默假成功等 P0 缺陷随旧插件一并消失。
- `C# 脚本编辑器` 缺失意味着首期不支持用户自定义 C# 脚本；若二期恢复，需另立 ADR 并只采用纯 WPF 方案。
- 验收核对：A 类 13 + B 类 16 + C 类 31 = 60，与 `04 Plugin` 磁盘工程总数一致（见[路线图](../00-路线图与阶段验收标准.md) Phase 5 的依赖扫描与收口门禁）。
