# ADR-009：节点永久 ID、引用迁移与 Studio 布局/视口数据边界

- 状态：已批准（Accepted；负责人 2027-01-01 批准）
- 日期：2027-01-01
- 关联：[AGENTS.md](../../AGENTS.md)、[README.md](../../README.md)、[路线图与阶段验收标准](../00-路线图与阶段验收标准.md)、[开发进度日志](../05-开发进度日志.md)、[当前行为说明](../07-当前行为说明.md)、[Studio 交互基准](../08-Studio交互设计基准.md)、[ADR-003](ADR-003-json-project-format.md)、[ADR-008](ADR-008-platform-seam-and-open-tool-contracts.md)、[GLOSSARY.md](../../GLOSSARY.md)

## 0. 负责人审批决策（2027-01-01，Pre-B1 启动）

1. **1B（布局形态）**：采用**左右双区参数浮窗**方向（流程画布与图像/结果为主区，参数浮窗覆盖流程画布一侧；具体像素与控件在 B-1 设计评审再定）。本阶段仅按 ID 保留布局与视口数据边界，**不实现任何 UI**。
2. **2B（节点标识，取代原路线报告 2A）**：采用**永久节点 ID**，把节点间引用从名称迁移为 `@节点ID:端口`，布局/视口键也按 ID 保存；**不再采用**“节点名唯一 + 改名时同步重写引用文本”的 2A 方案，**禁止文本全局替换**。显示名称保持可改、节点移动不换 ID、复制生成新 ID 并映射内部引用。
3. **3A（扩展加载）**：采用**指定扩展重启加载**（配置指定的扩展在重启后装配；明确非热插拔）。本阶段仅记录决策与边界，**不实现插件加载器**，不提前进入 B-2c/B-3a。

## 1. 背景与问题

B-0 基线（`5f0d7ae`）的节点仅有可变显示名 `Name`，所有链接 `"节点名:端口"`、表达式标识符、条件/循环边界、旧 `mChar_Info` 运算、匹配 ROI 键与 6418 工站设置都依赖名称；`ProjectJson.ValidateNodes` 未拦截同流程重名，改名/复制/删除会造成静默断链或错绑，保存后也无法区分来源版本是否可覆盖。原路线报告 2A 通过“唯一名 + 改名重写文本”规避，但改名重写涉及多工具参数、表达式、嵌套分支、工站扩展字段和布局键，易遗漏且属于名称耦合；负责人因此批准 2B 永久编号。

## 2. 决策

### 2.1 格式版本、来源版本与升级另存

- 保留 `schemaVersion = 2` 作为**旧名称引用模式**（`ProjectJson.CurrentSchemaVersion` 仍为 2），保证既有 v1/v2 工程、测试与旧行为零破坏；新增公开 `ProjectJson.CreateNodeIdentityDocument<T>()` 创建显式 `schemaVersion = 3` 新文档（`new ProjectDocument<T>()` 默认 v2 兼容）。
- 新增 `schemaVersion = 3`（`ProjectJson.NodeIdentitySchemaVersion`）：节点新增必填 `id`（JSON `id`，v2 中省略）；节点间引用写作 `@<id>:<port>`；其他顶层段（`metadata`/`cameras`/`calibrations`/`extensions`/`hmi`/`Flows`）沿用 v2 结构。
- `ProjectDocument<T>.SourceSchemaVersion` 记录来源文件实际版本（1/2/3；新建 0），`SourcePath` 由 `ReadFile` 记录；读取与升级均不改原件。
- **升级另存规则**：`ReadFile` 打开的工程若 `target == SourcePath`：`SourceSchemaVersion == 1` 一律拒绝覆盖；`SourceSchemaVersion == 2` 且内存升级到 v3 时拒绝覆盖；v3 来源允许原地正常保存；新建文档不受限。违反时抛 `ProjectSaveRequiresSaveAsException`，原件字节不变。`ProjectIdentityMigration.Upgrade` 仅在内存升级，不写磁盘；规划期预校验 v3 名称不变量，应用阶段在节点状态、工站克隆与扩展字典工作副本上执行，任何扩展应用错误/异常或 v3 校验失败均完整回滚节点 `Id`/`Parameters`、工站原引用、扩展原字典与版本/来源信息，并转抛 `InvalidDataException`，同一实例纠正输入后可重试。
- v1 仍走既有严格只读迁移到内存 v2（无 ID）；v2 严格拒绝节点 `id`（含显式 `"id": null`，嵌套节点同样拒绝）；v3 严格要求所有节点（含嵌套条件/循环）有合法且全工程唯一 `id`。未知顶层扩展键与 `hmi` 按既有确定性透传保留；未知工具节点参数不改写并原样往返。

### 2.2 节点 ID、名称与校验

- `ProjectNode.Id` 格式 `[A-Za-z][A-Za-z0-9_]{0,63}`（`NodeIds.IsValid`）；v3 全工程唯一（跨流程）；同流程显示名（含嵌套）仍唯一；v3 显示名不得以 `@` 开头，且不得与流程内任一节点 ID 及其 `@id` 冲突（避免运行时别名空间冲突）。
- 公开 ID 分配：`NodeIds.AllocateNextId<T>(ProjectDocument<T>)` 跨全工程流程扫描现有 ID 与显示名，确定性返回最小未占用 `n_XXXX`；`NodeIds.AllocateNextId<T>(ProjectFlow<T>)` 仅扫描该流程（单流程场景使用；多流程文档应使用文档重载）。迁移分配 ID 同样按文档流程顺序、流程内先序（自身→Then→Else→Body）确定性分配并预留全部显示名，不写随机 GUID，`n_0001` 等名称冲突安全避让；无法安全避让的名称（如 `@` 开头）在应用前显式失败且零修改。
- 旧 v1/v2 持久化文件亦校验同流程显示名唯一（消除相同名在数据总线的静默覆盖）；legacy 内存手工流程保留既有 `ClearNode` 同名清理语义以兼容既有回归用例，但持久化与 v3 运行均拒绝重名歧义。
- 复制要求 v3：流程级 `NodeReferenceService.CopyNode(flow, nodeId, reservedNodeIds)` 与文档级 `CopyNode(ProjectDocument<T>, ProjectFlow<T>, string)`（多流程文档必须使用文档重载）深拷贝子树，为全部副本生成新 ID 与唯一显示名（`原名_1` 递增），新 ID 与生成名称双向避让现有/预留 ID 与流程内名称；仅将复制集合内部的 `@旧ID:port` 重映射到新 ID，外部引用保持；不复制布局条目；Matching 节点局部 ROI 键（`mRoiList` 与 `rois`，`<名>Search`/`<名>Templet`）按新名更新，未知工具参数不改写。
- 改名：`RenameNode` 在修改前预检名称非空、非 `@` 开头、不与流程内任一节点 ID 冲突（含自身）且不重名，失败零变更并抛 `InvalidOperationException`；成功后节点 ID 不变，不重写任何跨节点引用，仅节点自身局部 ROI 键随显示名更新；普通文本参数不参与替换。
- 删除：返回被删节点/子树全部 ID、剩余节点与扩展字段中指向任一被删节点（含嵌套子孙）的引用影响清单（去重）；扩展影响扫描在节点移除前逐个被删 ID 执行，保证被删节点显示名可解析；不改写剩余引用；悬空 `@id` 在绑定/运行时显式失败（`PARAM_NODE_REF_UNRESOLVED`），即使新增与已删节点同显示名（或显示名为已删旧 ID）的节点也不会错绑；文档级删除同时移除被删 ID 的布局条目，不动视口与其他扩展。

### 2.3 结构化引用迁移（禁止全局文本替换）

- 在 `Veyora.Flow` 集中维护内建工具引用字段白名单 `NodeReferenceSchema`（覆盖 15 个内建工具绑定器中的链接、表达式与旧 `mChar_Info`/`operations` 字段别名）；未知工具不扫描不改写。
- 链接字段：仅 `节点名:端口` 形态按结构拆分并映射为 `@id:端口`；占位符 `数据链接`/`链接数据`、数字/文本字面量、变量引用保持原样；未解析节点、畸形引用聚合为错误并使升级失败且**文档零部分修改**。
- 表达式（`DataCompute` 与赋值等）按词法 token 处理：仅改写链接/引号操作数内的链接 token，函数名、变量、数字与无关文本保持原样；`DataComputeExpressionEvaluator` 标识符起始支持 `@` 以解析 `@id:Port`。
- v3 绑定校验：已知引用字段中出现旧名称引用、畸形 `@` 引用或悬空 ID 分别返回 `PARAM_NODE_REF_NAME_FORBIDDEN` / `PARAM_NODE_REF_INVALID` / `PARAM_NODE_REF_UNRESOLVED`，绝不静默按名称回退；带节点 ID 未绑定的节点仍执行语法与旧名称拒绝（不查 ID 存在性），运行期覆盖 `FlowRunOverrides` 命中的白名单链接/表达式同样校验。
- 扩展层通过 `IProjectReferenceExtension` 参与升级前校验、升级应用与删除影响扫描。6418 工站 `ScrewSettings`（Datum/Bore/Head/Geometry/Silver）名称→节点 ID 迁移由 `Station6418.Domain` 的 `Station6418ProjectReferenceExtension` 实现，Flow/Platform 不引用任何 6418 类型；ID 模式下 6418 上游节点映射仅建 `Id`/`@Id` 键，避免显示名占用已删节点 ID。

### 2.4 运行时 ID 与显示名分离

- 运行时键 `FlowNodeIdentity.GetRuntimeKey(node)`：v3 为节点 ID，legacy v2 仍为显示名。`FlowNodeExecutionRequest` 暴露 `NodeName`（显示名，用于日志/覆盖表）与 `NodeId`/`RuntimeNodeKey`（身份键）。
- `TypedDataBus` 支持节点别名表（`显示名`/`ID`/`@ID` → 规范运行时键），`Set/ClearNode/TryGet/GetPortNames/TryResolveLink` 统一归一；`FlowExecutor` 每轮开始重新附加流程身份快照并绑定别名，防止改名或复制后旧别名残留；处理器发布总线统一使用 `request.RuntimeNodeKey`。
- `FlowExecutor` 对接（保留 Codex 生命周期状态机与在途释放语义）：`ClearNode`、条件 `Result` 读取/清理使用运行时键；嵌套条件/循环按各节点运行时键清理与回写，不串数据；跳过/未执行分支（含循环内条件与嵌套子树）按运行时键清空上一轮总线端口；在途关闭 `finally` 中总线释放异常仅记录日志，不覆盖本轮结果；执行报告 `NodeExecutionReport` 增加 `NodeId`，`FlowRunReport.TryGetNodeReport` 兼容显示名/ID/`@ID`/`@ID:端口` 并新增 `TryGetNodeReportById`。
- 表达式/条件/链接仍以 `@id:端口` 存储，求值时由总线别名解析到规范运行时键；已退役的旧名称引用不在 v3 参数中静默解析。

### 2.5 布局与视口数据边界（不实现 UI）

- 数据位置：`extensions["studio.layout"]`，不污染 `node.Parameters`。结构：
  `{ "version": 1, "flows": { "<flowName>": { "viewport": { "offsetX": 0, "offsetY": 0, "zoom": 1 }, "nodes": { "<nodeId>": { "x": 0, "y": 0, "collapsed": false } } } } }`
- 节点键严格为节点 ID：改名、移动/嵌套保持布局；复制不复制布局；删除仅清理被删 ID 条目；视口按流程保存；未知扩展键与布局结构内未知字段原样保留；数值要求有限且 `zoom > 0`，读取/写入/升级入口统一校验结构与数值边界。
- 旧名称键布局在升级时按唯一名称映射转为节点 ID，置换链不误报冲突，先移除全部旧键再写入新键，未匹配键原样保留（不静默丢弃或错绑）。
- 本轮不新增任何 WPF/XAML/ViewModel 或参数浮窗实现。

### 2.6 执行器与模板缓存（承接 Codex Pre-B1 交付）

- 保留 `FlowExecutor.Dispose` 原子交接：空闲立即释放总线，在途由该轮退出时释放，拒绝排队的后续执行；显式取消与在途资源只释放一次。
- 保留 `HalconModelCache` 按路径+模型种类分代缓存、`Rent` 按次租约 `using` 释放、`Invalidate(path)` 使当前代退役但在途租约继续有效、裸 `Borrow` 兼容到会话关闭；`MatchingNodeHandler` 使用 `Rent`。
- 现有仓库仅有 `IMatchingService.SaveModel` 底层能力，**尚无模板编辑器/试训成功写入 `.shm` 的生产入口**（B-2 范围）。记录 **B-2 接入要求**：模板保存/重训成功后按最终绝对路径调用 `HalconModelCache.Invalidate(fullPath)`；失败保留旧模板文件与旧缓存句柄，不提前失效。本轮不新做 UI 或加载器。

## 3. 考虑过的替代方案

- **路线报告 2A（唯一名 + 改名重写引用）**：改名须同步重写参数/表达式/条件/工站字段/布局键，容易遗漏或误替换；负责人以 2B 取代；否决。
- **在 v2 上直接加可选 `id` 而不新增版本**：新旧读取器无法从版本号区分语义，违反 ADR-003 版本显式契约与“来源版本可知”；否决。
- **用文本全局替换完成迁移/改名**：会误伤普通文本、变量、未知工具参数与同名前缀节点；否决。
- **运行时继续仅按显示名建总线键**：改名/复制/嵌套分支下身份不清且易串数据；否决。
- **把 6418 工站字段迁移硬编码进 Flow**：污染通用内核边界；否决，改由 `IProjectReferenceExtension` 留在扩展层。
- **在 Pre-B1 同时实现 1B 浮窗或 3A 扩展加载器**：超出本轮“数据边界 + 兼容迁移”范围且未获 B-1/B-2c 开工授权；否决。

## 4. 后果、边界与移交

- 旧 v1/v2 工程（含 5 份 6418 基线）可继续只读加载/按旧引用运行；升级到 v3 后通过 ID 稳定引用，改名保存复开可继续执行；原件在读取/升级/另存全过程中字节不变。
- v3 工程不可被不认识 v3 的旧读取器打开（明确版本拒绝），满足显式版本契约；v2 的 `id` 字段（含 null）严格拒绝。
- 6418 专有字段与运行时映射留在 `Station6418.Domain`；平台与 Flow 白名单守门继续通过。
- 后续 B-1 UI 需直接使用 `StudioLayoutService` 与 `NodeReferenceService` 的 ID 接口（多流程复制使用文档级重载），不得回退到名称键；B-2 模板编辑器需按 §2.6 接入 `Invalidate`；3A 实现时在组合根按配置重启装配扩展；`ProjectIdentityMigration.Upgrade` 与 `HalconModelCache.Invalidate` 的生产入口接线列为 B-1/B-2 接入项。
- **已知非阻断边界（后续接入前关注）**：`Upgrade<TStation>` 的工站工作副本采用 JSON 深克隆，当前生产 `TStation` 为 `StationData`；若未来用于非 JSON 可序列化、含循环引用或含运行态字段的工站类型，应在扩展未参与时跳过克隆或明确类型约束并补测试。`IProjectReferenceExtension.ApplyFlowMigration` 契约仅允许修改工站受控字段与自身扩展字段；扩展若改写节点结构/名称等非受控字段不在回滚快照范围。未绑定快照的 v3 节点绑定校验只做语法与旧名称拒绝，不查 ID 存在性；挂接执行/读取后由快照执行存在性校验。
- 独立复核关注点：v3 版本边界与另存保护、表达式/引用字段白名单完整性、同流程重名与重复 ID 规则、删除悬空显式失败、嵌套条件/循环运行时清洁、6418 扩展层边界与升级后精度、模板保存入口缺口与 3A 仅记录未实现。

## 5. 验证摘要

- 四组构建（dotnet Debug/Release、MSBuild Debug/Release）均 0 错误 0 警告；Debug/Release 全量测试各 **755/755** 通过（0 失败 0 跳过）。
- PreB1 定向 **34/34**；无 6418 平台 **24/24**；6418 旧工程精度回归 **26/26**；5 份旧工程（`6418-demo` 24 孔 + 其余 4 份 128 孔，共 **152 孔**）均经“v1 原件读取 → 挂载 6418 扩展升级 v3 → 改名 → 另存 → 复开 → 黄金精度 `<1e-6`”回放通过；Codex 生命周期 14 项（9 新增 + 5 既有）按名称核对全部通过。
- QuickAccept 8 步全部通过：当前快验回归集 **71/71**；脚本最低门禁保持历史基线 **66**（当前 71 与最低 66 为不同口径，历史轮次 TRX 独立保留不覆盖）。
- 双轴独立盲审及整改后独立复核均无阻断项；审查与整改过程记录、逐轮测试证据留存于仓库外过程工作区，不随仓库携带。
