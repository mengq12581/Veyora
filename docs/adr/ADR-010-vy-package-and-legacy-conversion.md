# ADR-010：工程单文件包 `.VY`、旧工程转换入口与 Studio 无扩展只读边界

- 状态：已批准（Accepted；负责人 2027-01-02 批准 `.VY` 单文件工程包方向，协调者 2027-01-02 审定入库）
- 日期：2027-01-02
- 关联：[AGENTS.md](../../AGENTS.md)、[README.md](../../README.md)、[路线图与阶段验收标准](../00-路线图与阶段验收标准.md)、[开发进度日志](../05-开发进度日志.md)、[当前行为说明](../07-当前行为说明.md)、[ADR-003](ADR-003-json-project-format.md)、[ADR-006](ADR-006-offline-migrator.md)、[ADR-008](ADR-008-platform-seam-and-open-tool-contracts.md)、[ADR-009](ADR-009-node-identity-and-studio-layout.md)、[GLOSSARY.md](../../GLOSSARY.md)

## 0. 负责人审批决策与本批口径

- 负责人已批准：引入 `.VY` **单文件工程包**作为工程交付/交换单位（B-1b 首批工作台配套）。
- 以下为 B-1b 落地并经审定的实施口径：`.VY` 仅作为 ADR-003 版本化 JSON 的外层封装、原件保护与失败原子性、旧 `.RV` 只经离线迁移器、6418 运行清单与生产图片保持外置输入、转换工具 `tools\Convert-6418Project.cmd/.ps1` 的使用边界、Studio 未安装 6418 扩展时的只读保护，以及本批（B-1b）的真实交付边界与独立测试入口。

## 1. 背景与问题

- [ADR-003](ADR-003-json-project-format.md) 确定 `.rvproj.json`（带 `schemaVersion` 的纯文本 JSON）为唯一工程文档格式，模型等二进制资源放在同级 `models/` 并以相对路径引用，分发工程须连同 `models/` 目录一并交付；目录式交付易漏拷、错配或把未引用文件一起带走。
- 旧用户手里仍有 `BinaryFormatter` 生成的 `.RV`，必须先经离线只读迁移器转为 `.rvproj.json`，运行时不得接触 `.RV`。
- 6418 的检测清单（`.tsv`）与生产图片按轮变化、体积大，属于**运行输入**而非工程资产，不能打进工程包。
- `Veyora.Studio.Wpf` 是通用工作台，[ADR-008](ADR-008-platform-seam-and-open-tool-contracts.md) 明确其不引用 `Veyora.Station6418.Domain`；未安装 6418 扩展时打开含 6418 专用数据的工程，既不能假装能编辑，也不能因升级/另存而破坏引用或静默丢资源。

## 2. 决策

### 2.1 `.VY` 是 ADR-003 版本化 JSON 的外层封装，不是新工程格式

- 工程文档格式仍以 [ADR-003](ADR-003-json-project-format.md) 与 [ADR-009](ADR-009-node-identity-and-studio-layout.md) 为准：包内 `project.rvproj.json` 仍是同一份版本化 JSON（v3 节点 ID 模式；或只读兼容的 v2/v1 来源经内存升级后的输出），`schemaVersion` 语义、v1 只读与 v2/v3 升级另存规则一律不变。`.VY` 不新增工程 schema 版本。
- `.VY` 自身只有外层版本清单 `vy-manifest.json`：`formatVersion = 1`、`kind = "veyora-vy"`，记录 `project { entry = "project.rvproj.json", schemaVersion, size, sha256 }` 与 `resources [{ path, role, size, sha256 }]`。
- 容器为标准 ZIP，根条目固定为清单、工程正文与被引用资源；资源角色只有 `model`（路径必须在 `models/` 下）与 `calibration`（路径必须在 `calibrations/` 下）。输出确定性：资源按路径 Ordinal 升序、固定条目时间戳。
- 只按引用收集：节点 `ModelPath`、标定配置 `calibrations[].data.resource` / `data.resources`、以及已装配包扩展登记的引用；不扫描目录，未引用模型、历史归档、运行清单、生产图片一律不入包。
- 归属：实现位于 `Veyora.Platform.Projects`（`ProjectSession<TStation>`、`ProjectPackageContracts`、`ProjectPackagePath`、`VyPackageManifest`、`VyPackageReader/Writer`、`IProjectPackageExtension` / `IProjectPackageSourceAwareExtension`），不引用 WPF 与 6418；6418 包校验留在 `Veyora.Station6418.Domain`（`Station6418ProjectPackageExtension`）。`Veyora.Platform.csproj` 仅新增框架引用 `System.IO.Compression`，不引入第三方包。
- 安全与限额：读取侧在解压前或流式校验中拒绝损坏 ZIP、目录条目、重名（含仅大小写）、清单外条目、缺件、大小/摘要不符、相对路径越界（`..`、盘符、反斜杠、保留设备名、控制字符、尾点空白）与越界上限；默认上限为包体 256 MiB、单条目解压 128 MiB、累计解压 512 MiB、清单 1 MiB、条目数 4096（测试/宿主可收紧，读写两侧执行同一口径）。全部校验通过后才解压到会话独占资源根（默认 `%TEMP%\Veyora\packages\vy-<guid>`，随会话/读取结果释放删除）；不写包外路径。
- 写入：内存完整构建后写同目录临时文件并 `Flush(true)`，再原子替换；失败或清理异常不遮蔽主因，不遗留半成品。另存 `.VY` 成功后会话资源根转为自持的独立解根，删除源目录后仍可继续保存与读取资源。
- 会话与来源：`.VY` 与 `.rvproj.json` 均可由 `ProjectSession<TStation>` 打开；保存/另存为 `.VY` 默认扩展名大写 `.VY`（识别大小写不敏感）。包扩展校验按文档来源分派：`.VY` 使用严格 `Package` 规则（如 6418 配方清单必须为包内安全相对路径），旧 `.rvproj.json` 使用 `LegacyJson` 规则（保留既有绝对/项目目录相对清单路径兼容）；工站设置节点引用校验在两种来源下都执行；未实现来源接口的扩展统一走严格包规则。产线隔离检测子进程始终装配 6418 包扩展；Studio 默认不装配任何扩展。

### 2.2 原件保护与失败原子性

- v1 `.rvproj.json` 严格只读迁移，读取/升级不改原件；`Save()` 回写 v1 原件路径，以及 v2 内存升级 v3 后覆盖同一 `.rvproj.json`，均返回 `PROJECT_SAVE_REQUIRES_SAVE_AS`（必须另存），原件字节不变；v3 来源允许原地正常保存。
- 打开失败（缺件、损坏、锁定等）不改变当前会话的文档对象、路径与资源根，不遗留解包目录；保存失败（缺资源、目标锁定、已打开包再失败等）不改变目标原件字节、当前会话与脏状态，不遗留临时/暂存文件。
- 错误语义显式：损坏/格式错误 `PROJECT_PACKAGE_CORRUPT`、清单非法 `PROJECT_PACKAGE_INVALID_MANIFEST`、路径非法 `PROJECT_PACKAGE_PATH_INVALID`、重复条目 `PROJECT_PACKAGE_DUPLICATE_ENTRY`、清单外条目 `PROJECT_PACKAGE_UNEXPECTED_ENTRY`、缺件 `PROJECT_PACKAGE_MISSING_RESOURCE`、摘要不符 `PROJECT_PACKAGE_HASH_MISMATCH`、锁冲突 `PROJECT_FILE_LOCKED`、扩展校验失败 `PROJECT_PACKAGE_EXTENSION_INVALID`、打开后文件被改 `PROJECT_FILE_MODIFIED` 等；异常携带稳定错误码，不吞异常伪造成功。

### 2.3 旧二进制 `.RV` 只经离线隔离迁移

- 运行时、Studio、产线操作端与转换工具都不得读取或反序列化 `.RV`：`ProjectSession.Open` 遇到 `.RV` 显式返回 `PROJECT_LEGACY_FORMAT_UNSUPPORTED`；转换脚本在加载受信任程序集之前即拒绝 `.RV` 并提示改用既有 `tools\Veyora.LegacyRvMigrator`（[ADR-006](ADR-006-offline-migrator.md)）；运行时代码零 `BinaryFormatter`。
- 迁移路径固定为两步：`.RV` →（`tools\Veyora.LegacyRvMigrator` 一次性只读离线迁移）→ `.rvproj.json` →（`tools\Convert-6418Project.cmd/.ps1` 或 Studio 通用工程另存）→ `.VY`。

### 2.4 外置输入与产线行为（6418）

- 运行清单（`.tsv`）与生产图片属于每轮外置输入，不入 `.VY`。产线操作端通过「选择清单」指定本轮清单；清单内图片相对路径按清单所在目录解析；旧 `.rvproj.json` 工程模式继续兼容绝对清单路径。
- `.VY` 包模式下，隔离检测子进程把模型与相对默认清单只从本进程私有解根解析，**不回退包外原目录**；包内无默认清单且用户未选择外部清单时返回 `MANIFEST_NOT_FOUND`，提示语含“点击‘选择清单’”指引，不泄露临时解根、包目录或默认清单相对路径。
- 产线文件选择对话框过滤器支持 `*.VY`、`*.rvproj.json` 与全部工程（外部清单仍由「选择清单」按钮指定）。双件模式可用单份 `.VY` + 外部左右清单运行（54 孔离线回放已实测）。

### 2.5 转换工具 `tools\Convert-6418Project.cmd` / `.ps1`

- 入口：`.cmd` 只查找并调用 PowerShell 7（`pwsh.exe`），找不到时明确报错，绝不回退 Windows PowerShell 5.1；`.ps1` 声明 `#Requires -Version 7.0` 并拒绝非 Core/低于 7 的宿主。
- 交互（双击 `.cmd`，无参数）：中文提示，依次以文件对话框选择源 `*.rvproj.json` 与目标 `.VY`；目标已存在时中文二次确认且默认按钮为「否」；`.cmd` 统一负责双击后的窗口停留，直接运行 `.ps1` 时由脚本自身等待回车。
- 非交互：`-InputPath <源.rvproj.json> -OutputPath <目标.VY> [-Overwrite] [-NonInteractive] [-AssemblyDirectory <受信任程序集目录>]`。退出码：`0` 成功；`1` 失败（参数/校验/IO/覆盖被拒）；`2` 用户取消（不写入任何文件）。不传 `-Overwrite` 时目标已存在直接失败。
- 实现：复用仓库已编译 Release（或 `-AssemblyDirectory` 指定）受信任程序集，经 `ProjectSession<StationData>` + `Station6418ProjectPackageExtension` 打开旧 JSON，`UpgradeToNodeIdentity(Station6418ProjectReferenceExtension)` 在内存完成 v1/v2→v3 与工站引用（节点名→永久 ID）迁移，再 `SaveAs` 输出 `.VY`；脚本内不自写 ZIP/JSON 迁移、不反序列化 `.RV`。先在目标目录写 `*.stage-<guid>.VY` 并重新打开自检（清单/摘要/资源/扩展/schemaVersion 3），全部通过后才原子 `File.Move` 到目标；任何失败清理暂存，源文件与已有目标逐字节不变。依赖本机已有 Release 构建产物（或显式指定目录），缺产物时给出检查目录与提示。
- 定位：这是当前 6418 旧方案（旧路径、含 6418 工站数据）在本批进入 `.VY` 的用户入口；Studio 无扩展只读保护不作为 6418 迁移入口。
- 对话框与 WinForms 边界：转换脚本使用 WinForms 系统文件对话框与确认框（`OpenFileDialog`/`SaveFileDialog`/`MessageBox`）；它属于**工具脚本**，**不属于 WPF 产品工程**，产品程序集与运行时代码仍保持零 WinForms 引用，不计入产品“零 WinForms 残余”红线。

### 2.6 Studio 未安装扩展时的只读保护与首批工作台边界

- Studio 本批不装配 6418 扩展，也不实现 [ADR-009](ADR-009-node-identity-and-studio-layout.md) 的 3A 指定扩展重启加载器。打开工程时若检测到以下任一情况，进入**只读保护**（错误码 `PROJECT_READ_ONLY_PROTECTED`）：含未识别/未内置工具（如 `ScrewResult`）、非空 `Station` 工站数据、顶层 `extensions` 中存在除 `studio.layout` 之外的未知扩展键、或 `.VY` 解根中存在无法由节点/标定/已装扩展重新收集的随包资源（资源根无法枚举也按最保守处理）。保护状态下：不升级版本、不改布局、不新增流程、禁止保存，仅允许安全查看并显示保护原因。
- 可编辑范围（仅内置工具 + `studio.layout` 的通用工程）：新建 v3 工程；打开 `.VY`；导入旧 `*.rvproj.json`（原件只读、内存升级 v3、另存 `.VY`）；拖动节点写节点位置、缩放/平移写流程视口与折叠状态，统一存入 `extensions["studio.layout"]`（按节点 ID 键控，`studio.layout` 内部未知字段与未知扩展键原样保留）；新增空流程；保存/另存 `.VY` 后复开还原布局与视口。保存/另存取消或失败、打开/导入失败均不丢当前现场。
- 首批工作台（B-1b）已实现范围：品牌 `Veyora Vision` 深色视觉工作站主壳（菜单/工具栏/状态栏）、均衡编辑（左 50/右 50）与大图调试（左 36/右 64）及可拖动分隔条（双击复位）、流程页签与当前流程切换、左侧分类栏 + 悬停三列工具卡（来自 `PlatformToolRegistry.Descriptors`：15 个内置工具、7 分类，不依赖 6418 域、不出现 `ScrewResult`）、流程画布（顶层节点、默认纵排、拖动/缩放/平移、顺序连接线、缩略导航、节点选择与面包屑、双击只读参数浮窗且夹取在画布区、只读保护提示条）、右侧图像/结果区（接入公共 `VisionCanvasControl`，无帧空态；当前结果仅列选中节点真实输出端口定义且数值为空态“—”；不显示任何模拟 OK/成功数据）。
- **本批不做（后续切片）**：节点增删/复制/改名/手动连线、流程重命名/删除、工具箱拖拽入画布、运行执行与结果回填、B-2 参数编辑器/链条选源/模板配置、设备/相机/执行服务、6418 扩展加载器（3A）、工程发布。

## 3. 考虑过的替代方案

- **只保留目录式 `.rvproj.json` + `models/` 作为交付单位**：多文件易漏拷、错配；否决作为推荐交付/分发单位，但保留 `.rvproj.json` 为可读、可 diff 的工程文档格式（ADR-003 不变）。
- **把模型/图片内嵌进工程 JSON（base64 或字段）**：违反 ADR-003“模型资产不内嵌 JSON、可独立版本管理”，且破坏可读/可 diff；否决。
- **`.VY` 内另定工程 schema 或另起版本号**：与 ADR-003/ADR-009 版本契约重复并可能分叉；否决，包内仍是同一 `project.rvproj.json`。
- **让 Studio 直接读 `.RV` 或内置 6418 扩展做迁移**：`.RV` 为 `BinaryFormatter`，按 ADR-003/ADR-006 必须隔离；Studio 不得强依赖 6418 域（ADR-008）且本批无加载器；否决。
- **Studio 无扩展时允许编辑 6418 工程并保存**：无法改写未知引用也无法回收未知资源，必致断链或静默丢资源；否决，改为只读保护 + 独立转换工具。
- **把运行清单/生产图片打进 `.VY`**：按轮变化且体积大，不属于工程资产；否决，保持外置输入。
- **转换脚本内用 `ConvertFrom-Json` / `Expand-Archive` 自写迁移**：易与内核契约漂移并绕过稳定错误码；否决，复用受信任程序集。
- **由 Studio 同步/内嵌轻量 ZIP 读写**：界面层重复造包格式；否决，统一走 `Veyora.Platform.Projects`。

## 4. 后果、边界与移交

- 交付形态：`.VY` 成为默认工程分发/交换单位；`.rvproj.json` 继续可读写、可 diff，并作为旧工程兼容与离线工具交换格式。
- 依赖边界不变：`Veyora.Platform` 零 WPF、零 6418；`Veyora.Studio.Wpf` 仅引用 `Wpf.Common` + `Platform`，不引用 `Station6418.Domain`；6418 包扩展与引用迁移在 `Station6418.Domain`，由产线隔离进程与转换工具按需装配。
- 已知边界与后续移交：
  1. **Studio 无 6418 扩展加载器（3A）**：6418 旧方案在 Studio 中仅只读查看；3A 接入后可按已安装扩展的 `ExtensionId` 与资源收集能力放开对应保护，当前一律保守只读。
  2. **转换工具仓内无自动化回归**：现有 38+9 用例 harness 在仓库外过程目录（不随仓库携带）；后续应沉淀最小回归进 `Veyora.Tests` 或独立测试入口。
  3. **转换工具依赖本机已编译 Release 程序集**（或 `-AssemblyDirectory`），脚本使用 WinForms 系统文件对话框与确认框；其为工具脚本、不属于 WPF 产品工程，产品程序集与运行时零 WinForms 引用。
  4. **标定资源约定尚无生产写入方**：`calibrations[].data.resource/resources` 目前由包层与测试覆盖，现有标定为内联 `data`；标定向导接入时按包层相对路径约定写入。
  5. **Studio 工程打开/保存在 UI 线程同步执行**：包上限 256 MiB 的极端场景可能卡顿，后续切片改可取消异步命令。
  6. **运行清单与生产图片外置**；真实相机/PLC/MES 未接入，仅离线回放。
  7. **StudioB1b 测试为独立工程，不在 `Veyora.sln`**：全量回归不会自动包含，必须单独运行统一入口（见下）。
  8. 非阻断评审建议（Standards S-02～S-14、增量复核 R-01～R-10 及后续接入项）统一沉淀到仓库外交接清单，不阻断本批提交。
- 独立测试入口：
  - 主回归：`dotnet test tests\Veyora.Tests\Veyora.Tests.csproj -c <Debug|Release> -p:Platform=x64`；快验 `tools\Test-QuickAccept.cmd`（8 步、最低门禁 66 项）。
  - Studio：`pwsh -NoProfile -File tests\StudioB1b\Run-StudioB1b.ps1`（可选 `-Release`、`-Filter`）；`tests\StudioB1b\StudioB1b.Tests.csproj` 为独立测试工程，**不在 `Veyora.sln` 与 `Test-QuickAccept.cmd` 内**，必须单独执行以免漏跑。
  - 转换工具：仓库外 harness `Invoke-Validation.ps1`（非交互 38 项）、`Invoke-Interactive.ps1`（中文交互 9 项）、`Verify-Package.ps1`（独立包验收），不随仓库携带。

## 5. 验证摘要

以下均为实测记录（证据留存于仓库外过程目录，不随仓库携带）：

- **转换工具**：非交互 38/38（初版与最终全量轮均通过，含五份旧工程 `6418-双件模拟验收`、`6418-demo`、`6418-multi`、`6418-products`、`carrier-54` 经 `.cmd` 在中文/空格路径下转 `.VY`、移机删源后仅凭 `.VY` 重开、源 16 个文件哈希前后一致、`.RV` 在加载程序集前被拒、默认不覆盖/取消不写/失败不破坏已有目标）；中文交互 9/9（连续两轮全过，转换脚本未改，最终全量轮未重跑）。
- **包 / 会话 / 安全 / 回放（`Veyora.Tests`）**：初版新增 15/15、Platform+ProjectTests 40/40、PreB1 38/38、RuntimeTests 15/15、StationEndToEndTests 2/2；整改后 `ProjectPackageReviewFixTests` 6/6 + `ProjectPackageReviewFixReplayTests` 4/4（Debug/Release 10/10），Platform+ProjectTests 46/46、PreB1 44/44、Runtime+E2E 17/17；`ProjectPackageTests` 6/6、`ProjectPackageSecurityTests` 5/5、`ProjectPackageReplayTests` 4/4。
- **双件 `.VY` 隔离回放 2/2**：单份 `.VY` + 外部左右清单与 108 张外部图片，54 孔逐孔对照黄金一致，隔离目录仅 1 个 `.VY`，删除源目录后重开；产线离屏窗口走查覆盖缺清单提示、单件 27/27 OK、双件 54 孔（31 OK / 23 NG）。
- **Studio 独立测试**：首批 29/29、初审整改红 8/8→绿 39/39（Debug/Release）、S-01 修复红 1/1→绿 1/1 后全量 **40/40（Debug/Release，退出码 0）**；S-01 阻断项已闭环。
- **并发 / 生命周期修复**：`TraceSqliteIndex` 零页窗口红→绿（`final-archive.trx` 4/4）；`LiveRunViewModel` 读图防抖红 2 失败→绿 4/4，定向 16 轮全过（Rapid 9/9，突发 Δ句柄 1~9，阈值 <100；ΔUSER 0~3，阈值 <10）。
- **Standards 单轴复核**：初审 1 阻断（S-01，已闭环）+ 13 建议；增量复核 **0 阻断** + 10 建议（R-01～R-10），前审 S-02～S-14 依据未变；建议清单沉淀于仓库外后续清单。
- **最终统一全量（2027-01-02，仓库外过程证据）**：串行四组构建（dotnet Debug/Release、VS MSBuild Debug/Release）全部通过，**0 警告 0 错误**；主测试 `Veyora.Tests` **Debug 788/788、Release 788/788**（0 失败）。此前一轮全量中 Release 曾出现 1 项 `TcpCommsChannelTests.ConcurrentConnectCalls_AreSerializedAndAcceptSingleClient` 失败（客户端并发连接完成早于服务端计数屏障，实际 0 期望 1）；隔离副本受控实验确认产品层并发 `ConnectAsync` 仅建立 1 条 TCP 连接、属测试时序缺陷，仅把该测试的计数断言移到 `PING/ACK` 往返之后（测试文件唯一改动，产品代码未改），随后两配置全量均 788/788。
- **快验与 Studio（未被上述测试时序修改影响，未补跑）**：`Test-QuickAccept.ps1` 8 步全过、产线门禁 **80/80**（脚本最低门禁 66，最终全量轮实测）；Studio Debug/Release 各 **40/40**（脚本执行与独立 TRX 补充运行，最终全量轮实测）。该轮后唯一增量是 `TcpCommsChannelTests.cs` 测试时序修复：快验门禁筛选 `Tests.Station6418` 不含该用例，Studio 测试工程不引用 `Veyora.Tests`/`Veyora.Devices`，且 Release 生产产物哈希与上一轮一致；因此如实注明未补跑。
- **审查与收尾**：协调者审定本 ADR 并授权收尾提交；本批未附独立 Spec 轴报告，不宣称 B-1 阶段整体完成。收尾按明文纪律完成待提交文件、暂存、`.git` 与有效 gitconfig 零密文核验后本地提交并普通推送至 `origin/main`（未强推）。
