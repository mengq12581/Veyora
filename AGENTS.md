# Veyora 项目约定（AGENTS.md）

> 本文件给所有进入 Veyora 仓库的 Agent 读：每次对话开始先读这里，再读与任务相关的 ADR 与阶段门禁。
> 只写**长期有效**的约定，过时即改，不向下堆历史；进度写 [`docs/05-开发进度日志.md`](docs/05-开发进度日志.md)；阶段门禁写 [`docs/00-路线图与阶段验收标准.md`](docs/00-路线图与阶段验收标准.md)；术语以 [`GLOSSARY.md`](GLOSSARY.md) 为准；架构决策以 [`docs/adr/`](docs/adr/) 为准（[ADR-001](docs/adr/ADR-001-wpf-halcon-canvas.md) ～ [ADR-010](docs/adr/ADR-010-vy-package-and-legacy-conversion.md)）。

## 1. 项目身份与技术栈

- 项目名 **Veyora**：6418 螺丝锁付视觉检测软件的纯 WPF 深度重构。
- 本地仓库 `E:\jst\6418new`；远端 `https://github.com/mengq12581/Veyora.git`。
- 老仓库 `E:\jst\6418` **严格只读**：只用于查源码、取样图、取算法**黄金真值**；不写入、不在其中构建、不格式化、不建分支、不提交。
- 技术栈（已拍板）：`.NET Framework 4.8`、C# 7.3、x64（对齐 HALCON 18.11 64 位；均以 `Directory.Build.props` / `.csproj` 实际配置为准）、100% 纯 WPF + MVVM（`CommunityToolkit.Mvvm`）、自建轻量现代工业风样式（不引入 HandyControl 等重型第三方 UI 库）、HALCON 18.11 `HImage` 纯 WPF `WriteableBitmap` 画布（见 [ADR-007](docs/adr/ADR-007-pure-wpf-canvas-without-hcanvas.md)，现场与开发机均无 `hcanvas.dll`）。
- 视觉库固定为 `lib/halcon18/` 内的 `Visiondotnet.dll` 18.11 与配套原生引擎；不升级，不混用本机其他 HALCON 版本。
- 交付形态：独立上位机程序（`Veyora.Station6418.Wpf` 产线操作端、`Veyora.Studio.Wpf` 工程师编辑端），另有无界面接入 `Veyora.Mcp`（引用 `Veyora.Platform`，6418 扩展由组合根按需装配）与独立无界面检测子进程（由 `Veyora.Station6418.Domain` 编排与检测）。
- 遵循 `csharp-hmi-development` v4.1（编码规范、Agent 协作契约、安全铁律）与 `E:\mattpocock-skills` 的 ADR / GLOSSARY 格式约定。

## 2. 工程结构与依赖方向（10 个生产工程 + `Veyora.Tests`，共 11 工程）

| 层 | 工程 | 职责 | 允许直接引用 |
|---|---|---|---|
| 底层 | `Veyora.Core` | 几何基元、`OperationResult<T>`、`RoiShape`、诊断日志/配置/配方契约 | 无（零依赖） |
| 引擎 | `Veyora.Halcon` | HALCON 18.11 封装、核心视觉算法算子、非托管句柄守卫、无界面叠加渲染 | `Core` + `lib/halcon18` |
| 引擎 | `Veyora.Flow` | 树形 AST 流程引擎、条件块/循环块/变量表、强类型数据总线、开放工具契约、`.rvproj.json` v1 严格读取/v2 读写 | `Core` |
| 引擎 | `Veyora.Devices` | 相机 `ICameraDevice`（海康/Basler/离线）、工站通信 `IStationComms`（PLC/扫码枪/电批/MES） | `Core` |
| 平台 | `Veyora.Platform` | 通用平台装配：9 个通用视觉处理器、`PlatformToolRegistry`、工具描述/参数绑定/编辑器工厂注册；零 WPF、零 6418 耦合 | `Core` `Halcon` `Flow` `Devices` |
| 工站域 | `Veyora.Station6418.Domain` | 6418 锁付判定编排与 `Station6418ToolPackage` 扩展、多产品配方/外圈示教、双件 54 孔批处理、SQLite 追溯、统计 | `Core` `Halcon` `Flow` `Devices` `Platform` |
| 表现 | `Veyora.Wpf.Common` | 双主题 Token、公共 MVVM 控件、`VisionCanvasControl`（纯 WPF `WriteableBitmap` + 托管矢量 6-ROI，见 ADR-007） | `Core` `Halcon` + `CommunityToolkit.Mvvm` |
| 表现 | `Veyora.Station6418.Wpf` | 产线操作端 EXE（浅色现代工控为主，可一键切深色） | `Wpf.Common` `Domain` |
| 表现 | `Veyora.Studio.Wpf` | 工程师编辑端 EXE（深色视觉工作站） | `Wpf.Common` `Platform` |
| 接入 | `Veyora.Mcp` | 原生 stdio JSON-RPC 2.0 MCP Server，dev / field 双模式 | `Platform` |
| 质量 | `Veyora.Tests` | 单元测试、黄金真值对照、边界/长稳/并发/MCP 回归探针 | 上述各工程（仅测试） |

- **单向依赖红线**：只能由上层指向下层。`Core` / `Halcon` / `Flow` / `Devices` / `Platform` / `Station6418.Domain` / `Mcp` 不得引用任何 WPF 工程；`Platform` 不得引用 `Station6418.Domain`；`Wpf.Common` 不得引用 `Station6418.Wpf`、`Studio.Wpf` 与 `Station6418.Domain`；`Studio` 与 `Mcp` 不得强依赖 `Station6418.Domain`（6418 扩展由组合根按需装配）。
- **统一工具扩展注册**：外部与领域工具扩展统一实现 `IVisionToolModule`，通过 `PlatformToolRegistry.RegisterModule` 注册；`Station6418ToolPackage` 已实现该契约并注册 `ScrewResult` 描述/处理器/参数绑定；描述端口须与处理器真实输出一致（含条件输出），默认参数模板须可被对应绑定器实际识别。
- **v1 只读保护与 v2 另存**：`schemaVersion = 1` 工程严格只读迁移，读取与运行不得改写原件；迁移后的工程保存统一输出 `schemaVersion = 2`（`ToolTypeId`）至目标文件（另存为 v2），禁止覆盖 5 份基线旧工程；v2 的 `cameras`/`calibrations` 校验 `Id` 非空且唯一，`extensions` 按 Ordinal 键序确定性输出，原子保存失败不得改动原件且清理异常不得遮蔽原始失败。
- **Pre-B1 节点永久 ID 与布局边界（2027-01-01 审批：1B 左右双区参数浮窗数据边界、2B 取代 2A、3A 记录不实现加载器）**：`schemaVersion = 3` 为节点 ID 模式，节点必填全工程唯一 `id`（格式 `[A-Za-z][A-Za-z0-9_]{0,63}`），节点引用写 `@节点ID:端口`，布局/视口存 `extensions["studio.layout"]` 且按节点 ID 键控；v1/v2 保留为旧名称引用模式只读兼容，读取/升级不改原件，v1 与 v2→v3 升级覆盖原件须抛 `ProjectSaveRequiresSaveAsException`（必须另存）；显示名可改、移动不换 ID、复制生成新 ID 并映射内部引用、删除/重名/悬空引用显式失败、禁止文本全局替换；6418 工站字段迁移留在 `Station6418.Domain` 扩展层；模板成功写入后 `Invalidate(path)` 为 B-2 接入要求（当前无模板保存 UI 入口）。详见 [ADR-009](docs/adr/ADR-009-node-identity-and-studio-layout.md)、`docs/07-当前行为说明.md` 与 `docs/05-开发进度日志.md`。
- **`.VY` 单文件工程包与旧工程转换（B-1b，[ADR-010](docs/adr/ADR-010-vy-package-and-legacy-conversion.md)）**：`Veyora.Platform.Projects` 提供 `ProjectSession<TStation>` 与 `.VY` 单文件工程包（标准 ZIP：`vy-manifest.json` + `project.rvproj.json` + 被引用 `models/`、`calibrations/` 资源）；包内仍是 [ADR-003](docs/adr/ADR-003-json-project-format.md) 的版本化 JSON，`.VY` 不另立工程 schema 版本（只新增外层 `vy-manifest.json`，`formatVersion = 1`、`kind = "veyora-vy"`）。资源只按引用收集；6418 运行清单（`.tsv`）与生产图片属**外置输入**不入包，产线「选择清单」指定。v1 只读；v1 回写与 v2→v3 升级覆盖同一 `.rvproj.json` 一律拒绝另存（`PROJECT_SAVE_REQUIRES_SAVE_AS`）；打开/保存失败不改当前现场与目标原件、不遗留临时/解包文件，`.VY` 写入走同目录临时文件刷新后原子替换。旧 `.RV` 仍只经 `tools/Veyora.LegacyRvMigrator` 离线只读迁移；运行时、Studio、产线与转换工具均拒绝直接读取 `.RV`。6418 旧 `*.rvproj.json` → `.VY` 入口为 `tools/Convert-6418Project.cmd/.ps1`（仅 PowerShell 7、复用已编译 Release 受信任程序集、默认不覆盖、暂存自检后原子提交）。Studio 不装配 6418 扩展（3A 加载器未实现）：打开含未识别工具（如 `ScrewResult`）、非空 `Station`、`studio.layout` 外未知顶层扩展键或 Studio 无法重新收集的随包资源时进入只读保护（`PROJECT_READ_ONLY_PROTECTED`），禁止升级/编辑/保存并显示原因。6418 包扩展校验留在 `Station6418.Domain`（`Station6418ProjectPackageExtension`），按来源分派严格包规则与旧 JSON 兼容规则。
- **Studio 独立测试工程**：`tests/StudioB1b/StudioB1b.Tests.csproj` 不在 `Veyora.sln` 与 `tools/Test-QuickAccept.ps1` 内，全量回归不会自动包含；必须单独运行 `pwsh -NoProfile -File tests/StudioB1b/Run-StudioB1b.ps1`（可选 `-Release`、`-Filter`）。主回归仍为 `Veyora.Tests`。
- [ADR-006](docs/adr/ADR-006-offline-migrator.md) 另授权 `tools/Veyora.LegacyRvMigrator` 离线 EXE，仅测试工程可引用，禁止进入产品发布；它修订了 ADR-002/003 中迁移器的物理归属。`Veyora.Flow` 的 JSON 序列化使用 `Newtonsoft.Json` 13.0.3。
- 不自行新增其他工程、不移动工程边界；确需调整须先写新 ADR 并同步本表、`README.md` 与路线图。
- 解决方案入口 `Veyora.sln`；源码在 `src/`，测试在 `tests/Veyora.Tests/`，HALCON 只读依赖在 `lib/halcon18/`，公共构建配置在 `Directory.Build.props`。

## 3. 功能范围（档位 1 · 精简实用档）

- **核心必留 13 项**：`Camera`、`Matching`、`PositionCorrection`、`MeasureCircle`、`BuildPp`、`CreateROI`、`LumaCheck`、`IF`、`IFElse`、`IFEnd`、`ScrewResult`、`MeasureCalib`、`CalibCoord`（九点标定）。
  - `IF/IFElse/IFEnd` 已收敛为 `Veyora.Flow` 内置**条件块**（`ConditionBlock`），不再作为独立插件。
  - `ScrewResult` 的批处理、多产品配方、外圈示教升格为 `Veyora.Station6418.Domain` 领域服务；单孔判定保留为 6418 领域扩展包注册的工具（`ToolTypeId = "ScrewResult"`），不内建进通用内核枚举。
  - 实际需要独立重铸的核心视觉算子为 **10 个**（上述 13 项去掉 IF 三件套）。
- **首期纳入的 B 类能力**：`仿射变换`（配九点标定）、`数据计算`（强类型公式）、`延时`、`循环 + 变量`（收敛为 `Veyora.Flow` 内置能力：`LoopBlock` + `VariableTable`）。
- **升格为独立后台正规服务**：`通信收发`（PLC/扫码枪/电批/MES → `Veyora.Devices`）；`存图/追溯归档` → `Veyora.Station6418.Domain` 归档服务。
- **首期不做（二期按需）**：`畸变标定`、`直线测量`、`拟合圆形`、`C# 脚本编辑器`、`独立图像显示`。
- **直接剥离归档**：31 个 C 类老开源冗余插件（清单见 [`docs/adr/ADR-004-plugin-scope-tier1.md`](docs/adr/ADR-004-plugin-scope-tier1.md)）。
- 未经新 ADR，不得把上述排除项重新塞回首期，也不得从老仓复制旧插件代码或淘汰 DLL 进新仓。

## 4. 工程红线（必须遵守）

### 4.1 架构与分层

- **零 WinForms 残余**：任何工程不得引用 `System.Windows.Forms`、`WindowsFormsHost`、`RexUI`、`WinFormsUI`、`Ookii.Dialogs.WinForms`、`ScintillaNET` 等；不得出现 `Application.DoEvents()`。内核/领域/设备/引擎/接入层一律禁止弹窗，表现层只用纯 WPF 对话框，不用 WinForms `MessageBox.Show`。工具脚本 `tools/Convert-6418Project.ps1/.cmd` 使用 WinForms 系统文件对话框与确认框，属工具脚本、不属于 WPF 产品工程，不计入产品零 WinForms 红线（产品程序集与运行时仍零 WinForms）。
- **零 `BinaryFormatter`**：运行时代码一律禁用；`.rvproj.json` 为唯一工程文档格式（`.VY` 单文件工程包仅是其外层 ZIP 封装，见 ADR-010）；运行时、Studio、产线与转换工具拒绝直接读取 `.RV`。唯一例外是离线只读的 `LegacyRvMigrator`（隔离边界，不得被任何产品工程引用、不得进入发布输出，见 ADR-003）。
- **零静态可变全局状态**：禁止 `Sol.mSol` 式全局单例字段与静态事件；流程会话、配方、数据总线、设备会话、日志一律依赖注入、按实例持有。
- **算子与 UI 解耦**：工具以稳定开放字符串 `ToolTypeId` 标识，执行实现 `IFlowNodeHandler`、参数绑定实现 `IToolParameterBinder`，外部模块通过 `IVisionToolModule` / `PlatformToolRegistry` 注册；参数编辑器工厂通过 `IOperatorEditorFactory` 仅在界面宿主注册，内核只持有 `object` 且不得引用任何窗口或控件类型。
- **失败语义显式**：禁止空 `catch {}`、禁止吞异常伪造成功；必须区分业务 NG、算法失败、用户取消（`OperationCanceledException`）、设备故障；错误信息带上下文；动作类超时先核对设备状态再决定是否重试。
- **资源所有权明确**：`HObject`（`HImage`/`HRegion`）、相机/通信句柄必须写明创建者、持有者与释放时机；画布 ROI 交互已按 [ADR-007](docs/adr/ADR-007-pure-wpf-canvas-without-hcanvas.md) 改为纯托管矢量引擎（不持有 `HDrawingObject`），若未来引入任何非托管回调委托仍必须强引用保活；禁止 `GC.Collect()` 掩盖泄漏。
- **MVVM 分层**：View/XAML 只管布局、样式、绑定与输入反馈；Code-behind 只管焦点、缩放、拖拽、窗口句柄与生命周期适配；ViewModel 管界面状态、命令、校验与调用服务，不持有窗口/控件、不直接调相机/PLC SDK；Model/Domain 不依赖任何 WPF 类型；Service 编排流程并向调用方返回结果与错误，不直接更新 UI。

### 4.2 编码与协作（`csharp-hmi-development` v4.1）

- 严守 View / Code-behind / ViewModel / Model / Service 边界；只改界面时不动算法、判定、采集、通信与绑定契约。
- MVVM 沿用 `CommunityToolkit.Mvvm`：`ObservableObject`、`[ObservableProperty]`、`[RelayCommand]`；不破坏既有绑定与源生成属性名。
- 禁止 `.Result` / `.Wait()` / `Thread.Sleep` / `Application.DoEvents()`；`async void` 仅限事件入口且入口兜底异常；长任务传 `CancellationToken`；互斥命令防重入并 `finally` 恢复状态；取消不等于设备已停。
- 数据查询可用 LINQ，但**设备调用、写库、发报文、重试等副作用严禁藏在惰性 LINQ 内**。
- 关闭窗口、卸载控件或切换配方严格按顺序：停接新任务 → 处理在途 → 退订回调 → 释放资源。
- 命名与格式：4 空格缩进、Allman 大括号、成员间空行；私有字段 `_camelCase`；异步方法 `Async` 后缀；布尔 `Is/Has/Can` 前缀；带量纲成员写明单位（`TimeoutMs`、`OffsetMm`、`AngleDeg`）；公有字段禁止，一律用属性；常量用 PascalCase。
- 坐标与量纲：严格区分 `Row/Column` 与 `X/Y`、像素与毫米、角度与弧度、算子耗时与流程总耗时；显示舍入不得改动计算与存储精度。
- 注释用中文写“为什么、约束、易错点”；公共接口、关键服务与复杂算法写 XML 文档注释。
- 现场可变参数（设备地址、通信参数、超时、阈值、路径、权限）必须外置配置；禁止硬编码 IP、路径、密码。

### 4.3 修改边界与安全

- 只改任务授权范围内的文件；并行任务中每组文件只有一名修改者；公共文件由集成者合入。
- 禁止顺手重构、全仓格式化、手改生成文件（`*.Designer.cs`、源生成器产物）；保留他人改动，无关问题只提示不顺手修；避免只转发无意义的薄层。
- 扩大范围（公共 API、协议、存储格式、数据库结构、依赖、OK/NG 规则、阈值）须先说明最小改动、影响与替代方案，确认后执行。
- 不关闭分析器、不删断言、不跳过测试来掩盖问题；修缺陷先复现并补回归；改完核对最终 diff。
- `git` 只加明确路径，禁止 `git add -A`；未经明确要求不 `git commit`、不 `git push`。
- 不猜硬件：地址、倍率、字节序、语义未确认一律标“待确认”，空白不算确认；未确认语义不发真实报文；真实设备写入、带电、部署、改现场配置须获得当次人工明确授权；不自动重启、不自动恢复输出。

### 4.4 明文纪律（TSafe）与 E 盘纪律

- 所有手写源码、配置、Markdown 文档必须是**纯明文**；以 `%TSD-Header-` 开头的文件视为密文，不得交付。
- 新建/修改文件优先使用内置编辑工具写明文；如工具输出被透明加密，用 `TsafeWriter.exe write <file>` 写明文或 `TsafeWriter.exe restore <file>` 还原；批量复制二进制走 `cmd /c copy /b`。
- 交付或每轮收尾前必须实测明文核验，结果须为 **0 密文**：
  - 扫描目录：`E:\HermesWorkMemory\tools\TsafeWriter.exe scan "<目录>"`
  - 检查单文件：`E:\HermesWorkMemory\tools\TsafeWriter.exe check "<文件>"`
- **E 盘纪律**：源码、构建输出、日志、临时文件、验证产物一律落在 `E:` 盘工作区（本仓库或 `E:\jst\6418-bot-work` 等既定目录）；严禁向 `C:` 盘输出任何过程文件或构建产物。Shell 一律使用 PowerShell 7（`pwsh`），不调用旧版 `powershell.exe`。

## 5. 每轮工作流

1. **先读上下文**：本文件 → 相关 ADR（[`docs/adr/`](docs/adr/)）→ 阶段门禁（[`docs/00-路线图与阶段验收标准.md`](docs/00-路线图与阶段验收标准.md)）→ 术语（[`GLOSSARY.md`](GLOSSARY.md)）→ 目标代码与测试。只读分析或审查任务不改文件。
2. **按范围实现**：在授权文件与行为范围内一次做完代码、必要调用方调整与测试；跨模块、跨轮、并行或涉及现场的任务，在任务说明或日志写清四项：目标与范围外事项、验收、依据、停止条件。
3. **验证后交付**：检查最终 diff，运行对应构建与测试；界面改动查绑定、命令可用性、主题作用域与窗口关闭清理；异步改动查重复点击、取消、超时与异常恢复；视觉改动用同一批脱敏样图对照数量、坐标、分数、判定与耗时；汇报实际改动、实测结果、假设与未验证项，严格区分“实测结论”与“推断”。
4. **更新记录**：有实质改动时向 [`docs/05-开发进度日志.md`](docs/05-开发进度日志.md) 追加条目（目标、完成内容与文件位置、关键决策及理由、依据、遗留与下一步）；契约或接口变化同步本文件、ADR 与路线图；软件行为变化后更新 `docs/07-当前行为说明.md`（Phase 3 起建立）。
5. **门禁**：未达到 [`docs/00-路线图与阶段验收标准.md`](docs/00-路线图与阶段验收标准.md) 中对应阶段的硬性出关门禁，不宣称该阶段完成。

## 6. 已确认的关键结论（2026-12-30）

- 项目名 **Veyora**；新仓 `E:\jst\6418new`（远端 `https://github.com/mengq12581/Veyora.git`）；老仓 `E:\jst\6418` 严格只读，作为算法**黄金真值**裁判与样图来源。
- 技术栈 W2 + F1 + 2A：`.NET Framework 4.8`、100% 纯 WPF + MVVM（`CommunityToolkit.Mvvm`）、自建轻量现代工业风样式（不引入 HandyControl 等重型第三方 UI 库）、HALCON 18.11 `HImage` 纯 WPF `WriteableBitmap` 画布（[ADR-007](docs/adr/ADR-007-pure-wpf-canvas-without-hcanvas.md)，原 `HSmartWindowControlWPF` 方案已修订）；零 WinForms / `RexUI` / `WinFormsUI` / `BinaryFormatter` 残余。
- 功能范围按 **档位 1（精简实用档）** 执行，详见 [`docs/adr/ADR-004-plugin-scope-tier1.md`](docs/adr/ADR-004-plugin-scope-tier1.md)。
- 固定为 11 个基础工程：10 个生产工程（`Veyora.Core`、`Veyora.Halcon`、`Veyora.Flow`、`Veyora.Devices`、`Veyora.Platform`、`Veyora.Station6418.Domain`、`Veyora.Wpf.Common`、`Veyora.Station6418.Wpf`、`Veyora.Studio.Wpf`、`Veyora.Mcp`）加测试工程 `Veyora.Tests`；`Veyora.Platform` 与工程边界调整依据已审定的 [ADR-008](docs/adr/ADR-008-platform-seam-and-open-tool-contracts.md)。
- 确认清单 **V01–V07 暂不作为当前离线重铸的阻塞项**；涉及真实硬件的语义仍保持“待确认”，上机前按确认流程补齐。
- 架构决策 [`ADR-001`](docs/adr/ADR-001-wpf-halcon-canvas.md) ～ [`ADR-007`](docs/adr/ADR-007-pure-wpf-canvas-without-hcanvas.md) 已接受并生效（ADR-006 修订 ADR-002/003 中迁移器归属；ADR-007 修订 ADR-001 画布基座为纯 WPF `WriteableBitmap` + 托管矢量 6-ROI 引擎）；[`ADR-008`](docs/adr/ADR-008-platform-seam-and-open-tool-contracts.md)（平台 Seam 与开放工具契约）、[`ADR-009`](docs/adr/ADR-009-node-identity-and-studio-layout.md)（节点永久 ID 与 Studio 布局边界）与 [`ADR-010`](docs/adr/ADR-010-vy-package-and-legacy-conversion.md)（`.VY` 单文件工程包、旧工程转换入口与 Studio 无扩展只读边界）已批准并生效。

## 7. 当前阶段

- **Phase 3：操作端 `Veyora.Station6418.Wpf` 纯 WPF 重铸**已由负责人确认验收通过（2026-12-31）；路线按“短期 B 通用低代码视觉平台 + 长期 C 可拖拽组态生产界面、6418 优先落地”调整为 B-0～B-4（见 [`docs/00-路线图与阶段验收标准.md`](docs/00-路线图与阶段验收标准.md)）。
- **B-0 平台 Seam 解耦与开放工具契约**已完成实现、双轴独立盲审（需求轴 + 规范轴）与有效问题修复回归，ADR-008 已审定并落入 `docs/adr/`；修复结果待独立复核。
- **Pre-B1**：负责人已批准启动并拍板 1B/2B/3A 决策；永久节点 ID（schemaVersion 3）、引用迁移、布局/视口数据边界、执行器与模板缓存生命周期集成已实现并通过双轴独立盲审、整改与独立复核（均无阻断项；四组构建 0 警告 0 错误、Debug/Release 755/755、PreB1 34/34、5 份旧工程 v3 升级改名保存复开 152 孔精度回放通过、Codex 14 项按名称核对通过、QuickAccept 8 步通过且当前回归集 71/71、最低门禁 66）；[ADR-009](docs/adr/ADR-009-node-identity-and-studio-layout.md) 已批准并落入 `docs/adr/`，按收尾授权完成文档校准与提交。
- **B-1b（2027-01-02，B-1 首批切片，已提交推送）**：Studio 首批工作台（`Veyora Vision` 主壳/双区/流程画布/只读参数浮窗/只读图像结果空态）、`.VY` 单文件工程包与 6418 旧工程转换入口 `tools/Convert-6418Project.cmd/.ps1` 落地；SQLite 零页竞态与产线读图防抖修复；[ADR-010](docs/adr/ADR-010-vy-package-and-legacy-conversion.md) 已批准并落入 `docs/adr/`。Standards 初审 1 阻断（S-01，已闭环）+ 13 建议、增量复核 0 阻断 + 10 建议；最终四构建 0 警告 0 错误，主测试 Debug/Release 各 788/788，快验 8 步且产线门禁 80/80（最低门禁 66），Studio 独立测试 Debug/Release 各 40/40，转换工具非交互 38/38、交互 9/9。**B-1 整体未收口**：节点增删/连线/运行、B-2 参数编辑器、3A 扩展加载器（指定扩展重启加载）与工程发布仍未实现，不得提前宣称 B-1 完成。
- **B-1c（2027-01-02，B-1 Studio 编辑切片，已收尾提交推送）**：Studio 补齐顶层节点工具卡拖入创建、右键顶层节点编辑（删除/复制/复制参数/粘贴参数/重命名/禁用启用）与手动连线改序（同一父容器内原位重排，改变顺序须确认；不自动订阅/不自动绑定参数；右键“断开连接”为不可用占位，schemaVersion 3 顺序树无法无损持久化断线，本轮不可用、无需现在拍板，后续如需再做另立 ADR）；仅支持顶层节点编辑，嵌套节点拒绝，画布只渲染顶层节点。测试入口隔离（`Run-StudioB1b.ps1` 仅 E 盘工作根/分支键/RunId 隔离且拒绝覆盖）与 PATH 自动追加防护（4 个 dotnet 入口顶层设置并断言 `DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false` + 只读注册表 PATH 前后比对 + `tools/Test-DotnetPathGuard.ps1` 静态防回归 38/38 自检、4/4 仓内入口；User 级同名变量为协调者处理 PATH 污染时设置的预防措施并明确保留，不属于待清理遗留）。Standards 单轴独立复核 0 阻断（S-01～S-06、S-08 已整改复核；残余 R-01～R-06 与前轮 S-07/S-09 记入仓库外交接记录）。实测：Studio 独立测试 Debug/Release 各 148/148，四组构建 0 警告 0 错误，主测试 Debug/Release 各 788/788，`Test-QuickAccept` 首轮在增量 Release 构建挂起超 10 分钟未进入测试（根因未明），同冻结代码同脚本副本复跑一次 8/8 步、产线门禁 80/80（最低门禁 66）；仓库外手势走查同一快照 9 场景 98 断言通过（独立隐藏桌面无真实 Win32 捕获，部分路径由生产内部状态入口模拟，首轮 1 条断言因脚本重复坐标失败、非产品缺陷）；受测 395 文件与老仓零改动、注册表原始 PATH 前后哈希一致、明文扫描 0 密文。真实窗口物理鼠标/键盘走查、OpenSkydive 截图、真实缩放与触控、12 次重载无泄漏与实机联调未实测；**B-1 整体未收口**：流程重命名/删除、运行执行与结果回填、B-2 参数编辑器、3A 扩展加载器（指定扩展重启加载）、发布仍未实现，不得提前宣称 B-1 完成。
- **B-1d / B-1 收口（2027-01-02，B-1 Studio 运行与收口切片，已收尾提交推送）**：Studio 补齐离线调试运行（节点 7 态/首错定位/不可变历史，运行结束总线立即清零 `ActiveGuards == 0`）、右侧独立图像选源与真实结果回填（未运行/禁用/跳过/算法失败/已取消恒为“—”）、流程页签重命名（同步迁移 `studio.layout` 键）/删除（删前确认、唯一流程保护）与工程异步可取消 I/O（忙碌态取消、运行中禁用工程 I/O、切工程先排空旧运行、关窗有界排空）；终审阻断项 8 项与 2 处并发边界微修全部闭环，UI-01/UI-02 两处视觉缺陷与 SPEC-S01 三处过时文案修复，顺手清偿 B-1c 遗留 S-09/S-07/R-01/R-03。三路独立终审与复核均 0 阻断（Spec 轴 Gemini、Standards 轴 Claude、并发与非托管帧专项 Codex）。实测：Studio 独立测试 Debug/Release 各 **270/270**（原 148 + 新增 122），12 次连续工程重载 + 运行 + 显示帧压测 6 组 12 轮全部 `passed=true`（`ActiveGuards == 0`、GDI 增量 0、USER 增量 0、尾段 6 轮句柄净增 0），四组构建 0 警告 0 错误，主测试 Debug/Release 各 788/788，`Test-QuickAccept` 8/8 步且产线门禁 80/80（最低门禁 66），防护静检 38/38 + 4 入口，明文扫描 0 密文、老仓零改动；26 张离屏复截图确认 UI-01/UI-02/SPEC-S01 修复。**B-1 离线阶段收口完成，后续进入 B-2**；如实边界：真实窗口物理鼠标/键盘交互、真实系统 125%/150% DPI 缩放、跨物理机复制与真实相机/PLC/扫码枪/MES 实机联调未实测（离屏 `RenderTargetBitmap` 截图只证明渲染与绑定）；断开连接仍为占位不可用（不改 `schemaVersion 3`）；B-2 参数编辑器、6418 扩展加载器（3A 指定扩展重启加载）与工程发布尚未实现，不在本批。
- **B-2.0（2027-01-02，B-2 框架切片，已收尾提交推送）**：交付编辑器事务与公共控件框架——`Veyora.Flow` 的 AST 静态可达性分析与双阶段候选筛选（`FlowReferenceAnalyzer`、`BindingPhase`、`ReferenceReachability`）与通用参数校验契约、`PortDescriptor` 单位/条件输出/分组元数据与 15 工具元数据补全（`JObjectFactory` 默认值零改动）、`Veyora.Studio.Wpf.Editors` 草稿事务与前缀试算框架（`OperatorEditorSession`、`OperatorDraftTrialService`、`OperatorEditorCoordinator`、`ReadOnlyFallbackOperatorEditor`）、`Veyora.Wpf.Common` 公共编辑控件与 `@节点ID:端口` 双阶段选源增强（`ParameterValueEditorControl`、`ParameterFieldRow`、`DataLinkPicker*`）、Studio 二级浮窗宿主容器（`OperatorEditorHostControl`）与 7 处壳层接线；正式关闭 5 项 B-2 关键契约（`TBD-03/06/07/16/29`）。实测：四组构建 0 警告 0 错误，`Veyora.Tests` Debug/Release 各 **832/832**（原 788 + 新增 44），Studio 独立套件 Debug/Release 各 **310/310**（原 270 + 新增 40），`Test-QuickAccept` 8/8 步且产线门禁 **80/80**（最低门禁 66），`Test-DotnetPathGuard` 38/38 + 4 入口，Standards 独立审查复核 **0 阻断**，全仓与 `.git` 0 密文、老仓零改动。
- **B-2a（2027-01-02，B-2 首批 5 大核心视觉算子视图切片，已收尾提交推送）**：交付 `Veyora.Wpf.Common\Canvas\` 不可变叠加图层显隐/样式覆写（`CanvasOverlayRenderOptions`/`OverlayLayerStyleOverride`，仅重绘不跑算子不写历史）、圆卡尺交互模型与控制器（`CircleCaliperHandleModel`/`CircleCaliperController`，两端点优先命中 `>= 9 DIP`、内部整体平移 `> 3 DIP` 阈值、零硬编码演示值）与拖动期文本避让（`OverlayTextAvoidance`，`>= 14 DIP`）；`CreateROI` 内核与处理器增量扩展 `mROIType = 2..5`（支持全部 6 种 `RoiShape`，`0=Rectangle2`/`1=Circle` 历史语义与 152 孔黄金真值零变化）；5 大核心视觉算子参数编辑器注册入 `StudioAppComposition`——`Camera`（采图源与路径/标定链接）、`Matching`（参考中心与运行输出分栏 `TBD-06` + 独立三级模板草稿窗与 E 盘隔离暂存 `TBD-07` + 保存后对主/试算会话调用 `HalconModelCache.Invalidate`）、`PositionCorrection`（角度单位精确明示 + 一键从当前上游位姿创建基准）、`MeasureCircle`（圆卡尺画布双向同步 + `DisplayOverlay` 自绑定自身圆心 + 结果显示仅重绘）、`CreateROI`（6 形状切换与画布双向同步 + 只读守卫）；同步修复 `tools/AcceptanceEnvironment.ps1` 避开 `UAC_InputIndicatorOverlayWnd` 抢占 `Process.MainWindowHandle` 导致的预览退出超时。实测：四组构建 0 错误 0 警告，`Veyora.Tests` 双配置全量 **855/855**（含 `B2aCanvasCaliperTests` 23/23、`StationSoakTests` Debug 244ms / Release 212ms `< 300ms`、152 孔黄金回归与隔离守门全绿），Studio 独立套件 Debug/Release 各 **350/350**（原 310 + 新增 40），`Test-QuickAccept` **8/8 步门禁 80/80**（最低门禁 66），`Test-DotnetPathGuard` 38/38 + 4 入口，10 张 `1280×800` / `1920×1080` 离屏截图目视无裁切，独立只读审查复核 **0 阻断**，全仓与 `.git` 0 密文、老仓零改动。
- **B-2b（2027-01-02，B-2 其余 10 个通用算子视图与管理弹窗切片，已收尾提交推送）**：将其余 10 个内置通用算子参数编辑器全部注册入 `StudioAppComposition`（`BuildPp`、`LumaCheck`、`AffineTransform`、`MeasureCalib`、`CalibCoord` 独立标定草稿、`DataCompute`、`Delay`、`Condition`、`Loop`、`Assign`），实现 **15/15 内置通用工具 100% 图形化配参覆盖**（验收线 A 升级为全图形化配参零手写 JSON）；交付 3 个纯 WPF `VeyoraDialogWindow` 工程管理弹窗（相机管理 `Document.Cameras`、离线通信配置 `extensions["studio.comms"]`、流程变量管理 `Flow.Variables` 含删除前引用影响扫描）并接入菜单与工具栏；新增 `StudioKnownExtensionKeys.IsKnownStudioKey` 唯一真源，在会话网关、节点编辑、流程管理、手动连线四处统一放行 `studio.layout` 与 `studio.comms`（其余未知扩展键继续触发只读保护）；新增 `Studio.EditableComboBoxStyle` 修复可编辑下拉框闭合态空白与 3 处窄宽标签裁切；零修改 `Veyora.Flow`、`Veyora.Platform`、`Veyora.Wpf.Common`、`Veyora.Station6418.*` 及 `.csproj`。实测：四组构建 0 错误 0 警告，Studio 独立套件 Debug/Release 各 **419/419**（原 350 + 新增 69），`Test-QuickAccept` **8/8 步门禁 80/80**（最低门禁 66），`Test-DotnetPathGuard` 38/38 + 4 入口，`Veyora.Tests` 全量 854/855（`ProductionSourcesStayIsolated` 与 152 孔黄金回归等 854 项全过，既有 `StationSoakTests.ReplayWithQueriesExportAndStop` 在全量顺序执行下复现 ~2s 心跳尖峰，B-2b 未改产线/画布代码且 QuickAccept 门禁 80/80 全过，如实留记），16 张 `1280×800` / `1920×1080` 刷新截图目视无裁切无空白，独立只读审查复核 **0 阻断 0 空 catch**，全仓与 `.git` 0 密文、老仓零改动。**B-2 整体仍未收口：仅剩最后一批 B-2c（3A 扩展重启加载器 + 6418 专属视图 + 二开示例闭环），随后进入 B-2 大阶段双轴收口终审，不得提前宣称 B-2 完成。**
