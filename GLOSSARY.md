# Veyora

Veyora 是 6418 螺丝锁付视觉检测软件的纯 WPF 深度重构项目。本词汇表统一团队与 Agent 在工程、流程、视觉画布与 6418 业务域中的用词：同一概念只使用这里的首选术语及对应英文名，定义中加粗的词条表示本表内的其他术语。

> 日期：2026-12-30（最近更新：2027-01-02，补充 `.VY` 工程包相关术语）

## Language

### 工程与持久化

**工程文档（Project）**:
以带整数 `schemaVersion` 的纯文本 JSON 保存的 `.rvproj.json` 文件，是 Veyora 唯一的工程持久化格式，包含**流程树**、算子参数、多产品**产品配方**、标定引用与相机逻辑配置；可单独保存，也可作为 **`.VY` 单文件工程包** 内的 `project.rvproj.json` 载荷。
_Avoid_: 方案文件、配置文件、`.RV` 文件

**`.VY` 单文件工程包（.VY Project Package）**:
以标准 ZIP 单文件封装 `vy-manifest.json`、**工程文档** `project.rvproj.json` 与被引用资源（`models/`、`calibrations/`）的工程交付/交换单位；包内仍是**工程文档**的版本化 JSON，`.VY` 不另立工程 schema 版本，只按引用收集资源。
_Avoid_: 方案包、压缩包工程、新工程格式

**工程包清单（vy-manifest.json）**:
**`.VY` 单文件工程包**根条目的外层版本清单（`formatVersion = 1`、`kind = "veyora-vy"`），记录工程摘要与被引用资源路径、角色、大小与 SHA-256。
_Avoid_: 配置文件、索引文件

**外置输入（External Runtime Inputs）**:
6418 运行清单 `.tsv` 与生产图片等按轮变化、体积大的输入，属于运行输入而非工程资产，不打进**`.VY` 单文件工程包**，由产线界面「选择清单」指定。
_Avoid_: 工程资源、内置清单

**只读保护（Read-Only Protection）**:
Studio 未安装 6418 扩展时打开含未识别工具（如 `ScrewResult`）、非空工站数据、`studio.layout` 外未知顶层扩展键或无法重新收集的随包资源的工程所进入的保护状态（`PROJECT_READ_ONLY_PROTECTED`）：禁止升级、编辑与保存，仅允许查看并显示原因。
_Avoid_: 锁定模式、损坏提示

**转换工具（Convert-6418Project）**:
`tools/Convert-6418Project.cmd/.ps1`，把 6418 旧 `*.rvproj.json` 在内存升级 v3 后另存为**`.VY` 单文件工程包**的工具脚本；仅 PowerShell 7、复用已编译 Release 受信任程序集、拒绝 `.RV`，系统对话框属工具脚本而非 WPF 产品。
_Avoid_: 导入向导、升级程序

**旧工程文件（Legacy `.RV`）**:
老仓库 `E:\jst\6418` 用 `BinaryFormatter` 序列化运行时对象图生成的历史工程文件，只可经**旧工程迁移器**只读转换为**工程文档**；运行时、Studio、产线与**转换工具**均拒绝直接打开 `.RV`。
_Avoid_: 旧方案、老配置

**旧工程迁移器（LegacyRvMigrator）**:
仅用于离线、单向、只读解析**旧工程文件**并转换为**工程文档**的独立工具，不进入产线运行时依赖，也不进入发布输出。
_Avoid_: 转换脚本、导入向导、升级程序

**模型资产（Model Assets）**:
由**工程文档**同级 `models/` 目录外部引用的 HALCON 模板等二进制文件（如 `.shm`、`.ncm`），与 JSON 工程正文分离存放。
_Avoid_: 模型库、模板缓存

### 流程与算子

**流程树（FlowTree）**:
由顺序执行、**条件块**与**循环块**等节点组成的结构化 AST 流程模型，是**工程文档**中流程的唯一表达。
_Avoid_: 流程图、模块列表、平铺流程

**视觉算子（VisionOperator）**:
位于 `Veyora.Halcon` / `Veyora.Flow` 的无界面纯 C# 执行单元，遵循强类型输入/输出契约并返回 `OperationResult<T>`，不弹窗、不访问全局状态。
_Avoid_: 插件、模块、算子控件

**参数视图（OperatorEditorView）**:
位于 `Veyora.Studio.Wpf`、用于配置**视觉算子**的纯 WPF + MVVM 面板，基于事务快照实现“确认提交 / 取消完整回滚”。
_Avoid_: 属性窗体、设置弹窗、编辑窗体

**条件块（ConditionBlock）**:
**流程树**内置的 `If / Else` 控制流节点，以强类型数值比较决定分支，取代旧 `IF / IFElse / IFEnd` 三个平铺插件。
_Avoid_: 如果插件、IF/IFElse/IFEnd 三件套

**循环块（LoopBlock）**:
**流程树**内置的循环控制流节点，承载旧 `For / ForEnd` 的迭代语义并可读写**变量表**。
_Avoid_: For 插件、For/ForEnd 两件套

**变量表（VariableTable）**:
流程会话级、强类型的变量集合，供**流程树**节点读写并随**工程文档**保存。
_Avoid_: 全局变量、Sol 变量

**强类型数据总线（Typed Data Bus）**:
**流程树**节点间传递强类型结果（数值、几何、**视觉帧快照**等）的会话级通道，替代按中文字符串解析的隐式参数传递。
_Avoid_: 数据字典、结果字符串表

### 视觉与画布

**视觉帧快照（VisionFrameSnapshot）**:
不可变的单帧显示载体，持有独立生命周期的 `HImage`、几何叠加描述符与文本标注，供**视觉画布**线程安全渲染。
_Avoid_: RImage、显示缓冲、当前图

**视觉画布（VisionCanvasControl）**:
`Veyora.Wpf.Common` 中基于 HALCON 18.11 `HSmartWindowControlWPF` 与 `HDrawingObject` 的纯 WPF 图像控件，负责缩放、平移、自适应、坐标灰度读取、叠加层与交互 ROI，渲染**视觉帧快照**。
_Avoid_: RexView、HWindow_HE、图像显示控件、图像显示插件

**ROI 形状（RoiShape）**:
供**视觉画布**与**视觉算子**统一使用的纯 C# ROI 领域模型（圆、线、矩形等），取代旧 `RexView.ROI` 的重复定义。
_Avoid_: RexView.ROI、画布形状

**画布交互模式（CanvasInteractionMode）**:
**视觉画布**的互斥状态机（`PanZoom` / `EditRoi` / `BrushMask`），用于隔离平移缩放与 ROI 拖拽、掩膜笔刷之间的鼠标输入。
_Avoid_: 工具模式、鼠标模式

### 标定与几何

**九点标定（Nine-Point Calibration）**:
利用 9 点对应关系拟合像素坐标到批头/机械手世界坐标的变换矩阵并给出 RMS 误差的标定，与**仿射变换**配套使用；旧插件为 `CalibCoord`（`NPointCal`），按面独立保存。
_Avoid_: 手眼标定、坐标转换表

**测量标定（Measure Calibration）**:
确定像素与毫米换算比例并计算拟合误差的标定，对应旧插件 `MeasureCalib`，是把像素偏移换算为物理偏移的前提。
_Avoid_: 比例尺、Scale 设置

**仿射变换（Affine Transform）**:
把像素坐标按**九点标定**得到的矩阵换算为机械目标坐标的几何能力，对应旧插件 `AffineTrans`，首期与九点标定配套纳入。
_Avoid_: 坐标变换插件、位置修正

**位置修正（Position Correction）**:
核心视觉算子 `PositionCorrection`：按基准坐标或可见外圈做刚体仿射补偿并输出修正图，用于**锁前** / **锁后**基准对齐。
_Avoid_: 坐标补偿插件、旋转校正

### 6418 业务与追溯

**锁前（Pre-Fasten）**:
锁螺丝前的检测工位语义：检查壳体基准与上下孔对正，输出孔位偏移量供锁付判定使用。
_Avoid_: 前工序、锁前拍照

**锁后（Post-Fasten）**:
锁螺丝后的检测工位语义：复拍并检查漏锁（含空孔复核）、锁偏与黑/银钉色错装。
_Avoid_: 后工序、锁后拍照

**产品配方（PartRecipe）**:
特定型号工件的检测规格集合，包含产品版本、必检孔位点表（面/孔号/目标钉色/每孔限值）、全局灰度与偏距阈值以及各孔**外圈示教**数据。
_Avoid_: 机种、产品配置、Recipe 文件

**外圈示教（Rim Teaching）**:
针对单个孔位独立学习定位基准外圈（圆心与半径）的过程，用于局部精对齐，避免整件微小形变导致找孔漂移，结果写入**产品配方**。
_Avoid_: 外圈学习、圆拟合教学

**双件载具隔离（Dual-Part Carrier Isolation）**:
同一载具装夹 2 件产品（如 2×27=54 孔）时，按“载具 + 序列号 + 轮次”严格隔离结果与**追溯归档**，杜绝跨件串数。
_Avoid_: 双件模式、54 孔模式

**逐孔检测编排器（PartInspectionOrchestrator）**:
`Veyora.Station6418.Domain` 中调度单孔检测流水线的领域服务，通过只读参数上下文完成**产品配方**、**外圈示教**与批处理，取代旧 `Plugin.ScrewResult` 的批处理与临时篡改上游参数做法。
_Avoid_: 批处理插件、ScrewResult 批处理

**独立检测进程（Isolated Inspection Worker）**:
操作端按轮次托管拉起的独立无界面检测工作进程，防止 HALCON 非托管异常或超时拖垮产线操作界面。
_Avoid_: 后台线程、检测线程

**追溯归档（Trace Archive）**:
由无损原图 PNG、标注预览 JPG、逐孔 `result.json`（含当时生效的阈值快照）及 SQLite `history.db` 索引组成的 6 个月只增不覆追溯存储。
_Avoid_: 存图插件、日志文件夹、SaveImage

**运行源（IInspectionSource）**:
统一抽象离线清单回放（`OfflineManifestSource`）与真机硬件触发（`LiveHardwareSource`）的调度边界。
_Avoid_: 数据来源、触发方式

**黄金真值（Golden Truth）**:
由**只读对照老仓** `E:\jst\6418` 的旧程序对 5 份**旧工程文件**与脱敏样图产出的基准结果（每孔坐标、偏距、灰度、OK/NG），是新内核自动化回归的裁判基准。
_Avoid_: 参考值、期望值、基准截图

### 工程与协作

**只读对照老仓（Read-Only Legacy Baseline）**:
`E:\jst\6418` 仓库在本项目中的角色：只能读取源码、样图与**黄金真值**，禁止写入、构建、格式化或提交。
_Avoid_: 旧版本、备份仓

**阶段（Phase）**:
路线图中按硬性门禁划分的六个交付阶段（Phase 0–5）；阶段可以交叠开发，但只有满足门禁才算完成，不与**首期**、**二期**混用。
_Avoid_: 第一期、阶段一

**档位 1（Tier 1）**:
负责人拍板的精简实用范围：核心 13 项、首期 B 类能力（仿射变换、数据计算、延时、循环 + 变量）、升格后台服务（通信收发、存图/追溯归档），并明确排除 5 项二期能力与 31 个 C 类插件。
_Avoid_: MVP、最小版本、一期

**首期（Initial Scope）**:
按**档位 1** 交付的首个正式版本范围，覆盖核心 13 项、首期 B 类能力与升格后台服务。
_Avoid_: 第一期、第一阶段

**二期（Later Scope）**:
**首期**之后按需追加的能力范围（畸变标定、直线测量、拟合圆形、C# 脚本编辑器、独立图像显示）。
_Avoid_: 第二期、第二阶段

**确认清单 V01–V07（Confirmation List）**:
记录需求与硬件待确认事项的清单；负责人已确认 V01–V07 暂不作为当前离线重铸的阻塞项，但涉及真实硬件的语义仍保持“待确认”。
_Avoid_: 问题清单、待办表
