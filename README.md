# Veyora

**Veyora** 是 6418 螺丝锁付视觉检测软件的纯 WPF 深度重构项目，并演进为短期 B 通用低代码视觉平台（6418 优先落地）与长期 C 可拖拽组态生产界面：以 `.NET Framework 4.8` + 100% WPF/MVVM + HALCON 18.11 `HImage` 纯 WPF `WriteableBitmap` 画布，重建为 11 个基础工程（10 个生产工程 + `Veyora.Tests`）的分层架构，替代老仓库 `E:\jst\6418` 的 78 个解决方案条目 / 60 个插件 WinForms 大泥球。

| 项 | 内容 |
|---|---|
| 本地仓库 | `E:\jst\6418new` |
| 远端 | `https://github.com/mengq12581/Veyora.git` |
| 老仓库（严格只读对照） | `E:\jst\6418`（`main`；调研基线 `cc1e575`，文件版本 `1.0.0.14`） |
| 技术栈 | `.NET Framework 4.8` / C# 7.3 / x64 / 纯 WPF + `CommunityToolkit.Mvvm` + `Newtonsoft.Json` 13.0.3 / HALCON 18.11 |
| 功能范围 | 档位 1 —— 精简实用档（见第 4 节与 ADR-004） |
| 日期 | 2026-12-30 |

## 1. 项目定位

- 面向 6418 产线的螺丝锁付视觉检测：**锁前**（壳体基准、上下孔对正）与**锁后**（漏锁含空孔复核、锁偏、黑/银钉色错装），覆盖多产品**产品配方**、**外圈示教**、双件载具 54 孔批处理、SQLite **追溯归档**与生产统计导出。
- 两个表现端：产线操作端 `Veyora.Station6418.Wpf`（浅色现代工控为主，支持一键切深色）与工程师编辑端 `Veyora.Studio.Wpf`（深色视觉工作站）。
- 同一个无界面纯 C# 内核同时服务于独立检测子进程、`Veyora.Mcp`（stdio JSON-RPC 2.0，dev / field 双模式）与 `Veyora.Tests` 自动化回归。

## 2. 技术栈与已锁定约束（W2 + F1 + 2A）

- **W2（100% 纯 WPF）**：零 WinForms / `RexUI` / `WinFormsUI` / `BinaryFormatter` 残余；无 `WindowsFormsHost`、无 `Application.DoEvents()`、无 Win32 Airspace 遮挡。
- **F1（统一底座）**：全部工程 `.NET Framework 4.8`（C# 7.3）、x64，WPF + `CommunityToolkit.Mvvm`；运行时第三方依赖只保留 `CommunityToolkit.Mvvm` 与 `Newtonsoft.Json` 13.0.3（后者仅用于 `Veyora.Flow` 的 `.rvproj.json` 工程 JSON 读写）。
- **JSON 序列化**：`.rvproj.json` 工程文档由 `Veyora.Flow` 使用 `Newtonsoft.Json` 13.0.3 读写（与 `AGENTS.md` 一致）；不引入其他 JSON 或序列化框架，运行时代码零 `BinaryFormatter`。
- **2A（自建轻量现代工业风样式）**：不引入 HandyControl 等重型第三方 UI 控件库；按钮、表格、卡片、深浅色板全部由 `Veyora.Wpf.Common` 用原生 WPF 样式自建，工控机离线部署零隐患。
- **视觉引擎**：沿用 HALCON 18.11（`lib/halcon18/Visiondotnet.dll` 18.11 + 配套原生引擎）；因老仓与本机均无 `hcanvas.dll`，画布按 [ADR-007](docs/adr/ADR-007-pure-wpf-canvas-without-hcanvas.md) 采用 100% 纯 WPF `WriteableBitmap` 直读 `HImage` 像素 + 托管 `DrawingContext` 矢量 6-ROI 引擎（零 `hcanvas.dll` 依赖、零 WinForms、零 Airspace）。
- 详见 [`docs/adr/ADR-001-wpf-halcon-canvas.md`](docs/adr/ADR-001-wpf-halcon-canvas.md)、[`docs/adr/ADR-007-pure-wpf-canvas-without-hcanvas.md`](docs/adr/ADR-007-pure-wpf-canvas-without-hcanvas.md) 与 [`docs/adr/ADR-005-native-wpf-theme-and-dual-repo.md`](docs/adr/ADR-005-native-wpf-theme-and-dual-repo.md)。

## 3. 11 工程架构（10 个生产工程 + `Veyora.Tests`）

另有 [离线迁移工具](tools/Veyora.LegacyRvMigrator/README.md)，按 [ADR-006](docs/adr/ADR-006-offline-migrator.md) 隔离在 tools 中，仅用于可信旧工程转换。平台化工程边界与开放工具契约见 [ADR-008](docs/adr/ADR-008-platform-seam-and-open-tool-contracts.md)。

```text
[表现层 —— 100% 纯 WPF + MVVM]
  ├── Veyora.Station6418.Wpf    产线操作端 EXE：主界面、历史追溯、生产统计、隔离检测子进程
  ├── Veyora.Studio.Wpf         工程师编辑端 EXE：流程树、多屏画布、算子参数视图、向导（引用 Platform）
  └── Veyora.Wpf.Common         双主题 Token、公共 MVVM 控件、VisionCanvasControl（画布 + ROI 引擎）
          │ 依赖 ▼（仅向下，严禁反向依赖）
[无界面接入、平台与工站域]
  ├── Veyora.Mcp                stdio JSON-RPC 2.0 MCP Server（dev / field 双模式，引用 Platform）
  ├── Veyora.Station6418.Domain 6418 锁付判定编排与扩展包、多产品配方/示教、双件批处理、SQLite 追溯、Welford 统计
  └── Veyora.Platform           通用平台装配：9 个通用视觉处理器、工具目录/参数绑定/编辑器工厂注册（零 WPF、零 6418）
          │ 依赖 ▼
[引擎与硬件抽象层 —— 纯 C#，零 WinForms，零静态全局状态]
  ├── Veyora.Flow               树形 AST 流程引擎（条件块/循环块/变量表）、强类型数据总线、开放工具契约、.rvproj.json 读写
  ├── Veyora.Halcon             HALCON 18.11 核心视觉算子、非托管句柄守卫、无界面叠加渲染
  └── Veyora.Devices            相机 ICameraDevice（海康/Basler/离线）+ 工站通信 IStationComms（PLC/扫码枪/电批/MES）
          │ 依赖 ▼
[零依赖最底层]
  └── Veyora.Core               几何基元、OperationResult<T>、RoiShape、日志与配方/配置契约

[质量护栏]
  └── Veyora.Tests              单元测试 + 黄金真值对照 + 54 孔长稳/边界/并发/MCP 回归探针
```

| 工程 | 职责一句话 | 目录 |
|---|---|---|
| `Veyora.Core` | 零依赖底层契约与几何基元 | `src/Veyora.Core/` |
| `Veyora.Halcon` | HALCON 18.11 核心视觉算子与句柄守卫 | `src/Veyora.Halcon/` |
| `Veyora.Flow` | 树形流程引擎、数据总线、开放工具契约与工程 JSON 读写（`Newtonsoft.Json` 13.0.3） | `src/Veyora.Flow/` |
| `Veyora.Devices` | 相机与工站通信抽象 | `src/Veyora.Devices/` |
| `Veyora.Platform` | 通用平台装配、9 个通用视觉处理器与工具注册 | `src/Veyora.Platform/` |
| `Veyora.Station6418.Domain` | 6418 业务域、6418 扩展包、追溯归档、统计 | `src/Veyora.Station6418.Domain/` |
| `Veyora.Wpf.Common` | 双主题、公共控件、`VisionCanvasControl` | `src/Veyora.Wpf.Common/` |
| `Veyora.Station6418.Wpf` | 产线操作端 | `src/Veyora.Station6418.Wpf/` |
| `Veyora.Studio.Wpf` | 工程师编辑端 | `src/Veyora.Studio.Wpf/` |
| `Veyora.Mcp` | MCP Server | `src/Veyora.Mcp/` |
| `Veyora.Tests` | 测试与回归探针 | `tests/Veyora.Tests/` |

依赖方向：`Veyora.Core` 零依赖；`Halcon` / `Flow` / `Devices` 只依赖 `Core`（`Halcon` 另引用 `lib/halcon18`）；`Platform` 依赖 `Core` / `Halcon` / `Flow` / `Devices` 且零 WPF、零 6418；`Station6418.Domain` 依赖 `Core` / `Halcon` / `Flow` / `Devices` / `Platform`；`Wpf.Common` 依赖 `Core` / `Halcon` + `CommunityToolkit.Mvvm`；`Station6418.Wpf` 依赖 `Wpf.Common` + `Station6418.Domain`；`Studio` 依赖 `Wpf.Common` + `Platform`（不再强依赖 6418 域）；`Mcp` 依赖 `Platform`；`Veyora.Tests` 仅测试引用以上工程。完整红线见 [`AGENTS.md`](AGENTS.md)。

- **统一工具扩展注册**：内置工具与 6418 扩展（`Station6418ToolPackage`）统一实现 `IVisionToolModule` 并经 `PlatformToolRegistry.RegisterModule` 注册；工具描述端口与真实输出一致（区分条件输出），默认参数模板可被绑定器实际绑定。
- **v1 只读保护与 v2/v3 另存**：v1 `.rvproj.json` 严格只读迁移，读取/运行不改写原件，5 份基线旧工程禁止覆盖；保存迁移工程统一以 v2（`ToolTypeId`）另存至目标文件。v2 保持旧名称引用模式；Pre-B1 新增 v3 节点永久 ID 模式（节点必填全工程唯一 `id`、引用 `@节点ID:端口`、布局/视口按 ID 存 `extensions["studio.layout"]`），兼容旧 v1/v2 与表达式，v1 与 v2→v3 升级必须另存（详见 [ADR-009](docs/adr/ADR-009-node-identity-and-studio-layout.md)）。v2/v3 的 `cameras`/`calibrations` 校验 `Id` 非空唯一，`extensions` 按 Ordinal 键序确定性输出，原子写入失败不改原件且清理异常不遮蔽原始错误。
- **`.VY` 单文件工程包（B-1b）**：工程分发/交换推荐使用 `.VY` 单文件工程包（标准 ZIP：`vy-manifest.json` + `project.rvproj.json` + 被引用 `models/`、`calibrations/` 资源；包内仍是 ADR-003 版本化 JSON，模型资产不内嵌）；运行清单与生产图片保持外置输入不入包；旧 `.RV` 仍只经 `tools/Veyora.LegacyRvMigrator` 离线迁移，6418 旧 `*.rvproj.json` 经 `tools/Convert-6418Project.cmd/.ps1` 另存 `.VY`。详见 [ADR-010](docs/adr/ADR-010-vy-package-and-legacy-conversion.md)。

## 4. 功能范围（档位 1 —— 精简实用档）

| 类别 | 内容 |
|---|---|
| 核心必留 13 项 | `Camera`、`Matching`、`PositionCorrection`、`MeasureCircle`、`BuildPp`、`CreateROI`、`LumaCheck`、`IF`、`IFElse`、`IFEnd`、`ScrewResult`、`MeasureCalib`、`CalibCoord`（九点标定） |
| 收敛与升格 | `IF/IFElse/IFEnd` → `Veyora.Flow` 内置条件块；`ScrewResult` 批处理/多产品/外圈示教 → `Veyora.Station6418.Domain` 领域服务；实际核心视觉算子 **10 个** |
| 首期 B 类能力 | `仿射变换`（配九点标定）、`数据计算`（强类型公式）、`延时`、`循环 + 变量`（收敛为流程引擎内置能力） |
| 升格后台服务 | `通信收发`（PLC/扫码枪/电批/MES）→ `Veyora.Devices`；`存图/追溯归档` → `Veyora.Station6418.Domain` |
| 首期不做（二期按需） | `畸变标定`、`直线测量`、`拟合圆形`、`C# 脚本编辑器`、`独立图像显示` |
| 剥离归档 | 31 个 C 类老开源冗余插件 |

完整清单、数量校验（13 + 16 + 31 = 60）与取舍理由见 [`docs/adr/ADR-004-plugin-scope-tier1.md`](docs/adr/ADR-004-plugin-scope-tier1.md)。

## 5. 六阶段路线图（Phase 0 – Phase 5，B/C 重排）

> 2026-12-31 负责人确认 Phase 3 验收通过，路线按“短期 B 通用低代码视觉平台 + 长期 C 可拖拽组态生产界面、6418 优先落地”调整为 B-0～B-4（原 Phase 4/5 拆入 B 阶段；B-1 已由 B-1b 启动首批工作台实现，整体尚未收口）。详见[`docs/00-路线图与阶段验收标准.md`](docs/00-路线图与阶段验收标准.md)、[ADR-008](docs/adr/ADR-008-platform-seam-and-open-tool-contracts.md) 与 [ADR-010](docs/adr/ADR-010-vy-package-and-legacy-conversion.md)。

| 阶段 | 名称 | 硬性出关摘要 | 详情 |
|---|---|---|---|
| Phase 0 | 基线冻结与新底座立项 | 文档与 ADR 底座齐全且明文；10 工程骨架 0 警告构建；5 份 `.RV` 零报错迁移；老仓零改动 | [`docs/00-路线图与阶段验收标准.md`](docs/00-路线图与阶段验收标准.md) |
| Phase 1 | 纯 C# 内核与 6418 业务域重铸 | 无界面回归对标黄金真值 `< 1e-6`；`Test-Offline`/`Test-Boundaries`/`Test-Flows`/`Test-Carrier54` 0 失败；60 轮 HALCON 内存平稳 | 同上 |
| Phase 2 | 纯 WPF 公共基座与 HALCON 画布引擎 | 100/125/150% DPI 坐标误差 `<= 1 px`；降域旋转图 34/34 非黑屏；50 次 ROI 无崩溃；100 次切图句柄增量 `<= 5` | 同上 |
| Phase 3 | 操作端 `Veyora.Station6418.Wpf` | 已由负责人 2026-12-31 确认验收通过；产线门禁 66/66、全仓回归 0 失败 | 同上 |
| Phase 4 | 工程师端 `Veyora.Studio.Wpf` + 参数视图 + `Veyora.Mcp` | `Test-Editor(95)`、`Test-Mcp(61)` 全过；12 次工程重载达标；核心算子真窗体交互与截图验收 | 同上 |
| Phase 5 | 老 WinForms 彻底下线与离线发布收口 | 全量门禁 0 失败；输出 0 WinForms 业务引用；`Test-ReleaseOffline` 0 失败；`TsafeWriter` 0 密文 | 同上 |

各阶段详细目标、硬性出关门禁与验收方式以 [`docs/00-路线图与阶段验收标准.md`](docs/00-路线图与阶段验收标准.md) 为唯一准绳。

## 6. 与老仓 `E:\jst\6418` 的只读对照说明

- 老仓在本项目中**严格只读**，只承担两个角色：**算法黄金真值裁判**（老程序对 5 份 `.RV` 与样图的输出作为新内核回归基准）与**样图来源**（`artifacts/screw-samples/`、`verification/` 等脱敏样图只读复制到新仓测试资产，复制不移动）。
- 禁止向老仓写入任何文件、生成构建产物、格式化代码、创建分支或提交；参考老源码时只读浏览。
- 5 份既有旧工程（`6418-demo.RV`、`6418-multi.RV`、`6418-products.RV`、`6418-双件模拟验收.RV`、`carrier-54.RV`）只通过独立只读的 `LegacyRvMigrator` 一次性转换为 `.rvproj.json`；新运行时零 `BinaryFormatter` 依赖。详见 [`docs/adr/ADR-003-json-project-format.md`](docs/adr/ADR-003-json-project-format.md)、[`docs/adr/ADR-005-native-wpf-theme-and-dual-repo.md`](docs/adr/ADR-005-native-wpf-theme-and-dual-repo.md) 与 [`docs/adr/ADR-006-offline-migrator.md`](docs/adr/ADR-006-offline-migrator.md)。

## 7. 开发与验证

- 解决方案入口：`Veyora.sln`（11 个基础工程及 1 个离线工具，`.NET Framework 4.8`，C# 7.3）。
- 构建：使用 Visual Studio 2022 MSBuild 或 `dotnet build Veyora.sln`（以本机实测可用者为准）；测试：`Veyora.Tests`。实测命令与结果记录在 [`docs/05-开发进度日志.md`](docs/05-开发进度日志.md)。
- Studio 独立测试入口：`pwsh -NoProfile -File tests/StudioB1b/Run-StudioB1b.ps1`（可选 `-Release`、`-Filter`）。`tests/StudioB1b/StudioB1b.Tests.csproj` 为独立测试工程，未纳入 `Veyora.sln` 与 `tools/Test-QuickAccept.cmd`，全量回归不会自动包含，须单独运行。
- 交付前明文核验：`E:\HermesWorkMemory\tools\TsafeWriter.exe scan "E:\jst\6418new"` 与单文件 `check`，必须 0 密文。
- 全部源码、构建输出、日志与临时文件落地 E 盘；不向 C 盘输出过程文件。

## 8. 文档索引

| 文档 | 内容 |
|---|---|
| [`AGENTS.md`](AGENTS.md) | 给所有 Agent 的长期约定与红线（先读） |
| [`GLOSSARY.md`](GLOSSARY.md) | 领域统一词汇表（中英对照，术语以此为准） |
| [`docs/00-路线图与阶段验收标准.md`](docs/00-路线图与阶段验收标准.md) | Phase 0–5 目标、硬性门禁与验收方式 |
| [`docs/05-开发进度日志.md`](docs/05-开发进度日志.md) | 追加式开发进度日志 |
| [`docs/adr/ADR-001-wpf-halcon-canvas.md`](docs/adr/ADR-001-wpf-halcon-canvas.md) | 原生 `HSmartWindowControlWPF` 纯 WPF 画布与 ROI 引擎 |
| [`docs/adr/ADR-002-clean-core-and-flow-engine.md`](docs/adr/ADR-002-clean-core-and-flow-engine.md) | 解体 `VisionCore`，纯 C# 内核与树形流程引擎 |
| [`docs/adr/ADR-003-json-project-format.md`](docs/adr/ADR-003-json-project-format.md) | 版本化 `.rvproj.json` 替代 `.RV` + 只读迁移器 |
| [`docs/adr/ADR-004-plugin-scope-tier1.md`](docs/adr/ADR-004-plugin-scope-tier1.md) | 60 插件瘦身与档位 1 范围 |
| [`docs/adr/ADR-005-native-wpf-theme-and-dual-repo.md`](docs/adr/ADR-005-native-wpf-theme-and-dual-repo.md) | 原生 WPF + `CommunityToolkit.Mvvm` 样式与双仓策略 |
| [`docs/adr/ADR-006-offline-migrator.md`](docs/adr/ADR-006-offline-migrator.md) | 独立离线迁移边界：`tools/Veyora.LegacyRvMigrator`，修订 ADR-002/003 迁移器归属 |
| [`docs/adr/ADR-007-pure-wpf-canvas-without-hcanvas.md`](docs/adr/ADR-007-pure-wpf-canvas-without-hcanvas.md) | 100% 纯 WPF `WriteableBitmap` + 托管 `DrawingContext` 矢量画布与 6-ROI 引擎，修订 ADR-001 画布基座 |
| [`docs/adr/ADR-008-platform-seam-and-open-tool-contracts.md`](docs/adr/ADR-008-platform-seam-and-open-tool-contracts.md) | 平台 Seam 解耦、`Veyora.Platform`、开放工具标识/统一模块注册与 v2 工程格式 |
| [`docs/adr/ADR-009-node-identity-and-studio-layout.md`](docs/adr/ADR-009-node-identity-and-studio-layout.md) | 节点永久 ID、引用迁移与 Studio 布局/视口数据边界（Pre-B1） |
| [`docs/adr/ADR-010-vy-package-and-legacy-conversion.md`](docs/adr/ADR-010-vy-package-and-legacy-conversion.md) | `.VY` 单文件工程包、6418 旧工程转换入口与 Studio 无扩展只读边界（B-1b，已批准） |

> 说明：确认清单 **V01–V07 暂不作为当前离线重铸的阻塞项**；涉及真实硬件的语义保持“待确认”。
>
> 日期：2026-12-30
