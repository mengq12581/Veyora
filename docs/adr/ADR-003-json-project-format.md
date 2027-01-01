# ADR-003：采用版本化 JSON 工程格式 `.rvproj.json` 替代 `BinaryFormatter` `.RV`，并提供只读迁移器

- 状态：已接受（Accepted）
- 日期：2026-12-30
- 关联：[AGENTS.md](../../AGENTS.md)、[路线图与阶段验收标准](../00-路线图与阶段验收标准.md)、[ADR-002](ADR-002-clean-core-and-flow-engine.md)、[ADR-006](ADR-006-offline-migrator.md)、[ADR-010](ADR-010-vy-package-and-legacy-conversion.md)（`.VY` 外层工程包与旧工程转换，补充说明见文末）、[GLOSSARY.md](../../GLOSSARY.md)

老 `.RV` 用 `.NET BinaryFormatter` 直接序列化运行时对象图（连 `ObjBase.Icon` 等 WinForms 资源一起保存），任何类名或命名空间整理都会导致反序列化失败，且不可 Git diff、带有官方标记的反序列化安全风险。Veyora 因此以带 `schemaVersion` 的纯文本 JSON `.rvproj.json` 作为唯一工程持久化格式，并保留只读的 `LegacyRvMigrator` 一次性迁移既有 5 份 `.RV`。

## 决策

- **唯一格式**：Veyora 只读写 `*.rvproj.json`（**工程文档**），纯文本 UTF-8 JSON；运行时代码零 `BinaryFormatter` 引用。
- **内容边界**：工程文档保存 `schemaVersion`、**流程树**（顺序节点、`ConditionBlock`、`LoopBlock`、`VariableTable`）、算子参数、多产品**产品配方**、标定引用与相机逻辑配置；HALCON 模板等二进制**模型资产**放在同级 `models/` 目录并以相对路径引用，不内嵌进 JSON。
- **版本化**：
  - 顶层必须包含整数 `schemaVersion`（从 `1` 起，不兼容变更递增）；缺失或无法识别的版本必须报出明确错误，禁止静默猜测或降级打开。
  - 读取器不支持更高版本时必须拒绝打开并说明所需版本；每次递增版本必须伴随读取器中的显式迁移步骤与对应回归测试。
  - 读写使用与运行时类型解耦的显式 DTO / Schema，重命名内部类不得破坏已有工程文件。
- **确定性输出**：同一工程重复保存应产生稳定、可 diff 的 JSON（固定字段顺序与缩进约定）；时间戳、随机 GUID、机器绝对路径、运行期临时数据不得写入工程正文。
- **只读迁移器（`LegacyRvMigrator`）**：
  - 独立离线工具入口 `tools/Veyora.LegacyRvMigrator`（**物理归属已由 [ADR-006](ADR-006-offline-migrator.md) 修订**：不再放在 `Veyora.Station6418.Domain` 内，避免产线发布携带旧依赖；仅测试工程可引用其纯映射逻辑），只做单向读取**旧工程文件**（`.RV`）并输出**工程文档**（`.rvproj.json`），不回写 `.RV`。
  - 它是全仓唯一允许接触旧 `BinaryFormatter` 二进制的隔离边界，仅工具进程从指定可信沙箱加载旧程序集（见 [ADR-006](ADR-006-offline-migrator.md)）；不得被任何产品工程引用、不得进入发布输出；除它之外所有工程零 `BinaryFormatter` 引用。
  - 必须能将 5 份既有旧工程（`6418-demo.RV`、`6418-multi.RV`、`6418-products.RV`、`6418-双件模拟验收.RV`、`carrier-54.RV`）无报错转换，并把旧平铺流程中的 `IF / IFElse / IFEnd`、`For / ForEnd`、变量定义/赋值还原为新的**流程树**结构。
  - 迁移后的工程在 Phase 1 新内核上运行的结果须与老程序**黄金真值**一致（误差 `< 1e-6`）。

## 考虑过的替代方案

- **继续用 `BinaryFormatter` + 自定义 `SerializationBinder` 兼容旧类名**：仍被官方标记为不安全、不可读、不可 diff，每次重构都要维护 binder 映射；否决。
- **XML（`XmlSerializer` / `DataContractSerializer`）**：可读但冗长，字段演进与版本管理弱于 JSON，工具链与诊断也不如 JSON；否决。
- **Protobuf 等二进制 schema 格式**：体积小但 Git 不可读、无法人工审查与手改；工程文件并非高频大数据，不需要该权衡；否决。

## 后果

- 工程文件人类可读、可 Git diff、可评审；重构内部类型不再需要兼容旧对象图。
- Schema 成为显式契约：修改字段或语义必须同步调整 `schemaVersion`、读取迁移逻辑与回归测试，并在 [`docs/05-开发进度日志.md`](../05-开发进度日志.md) 记录。
- 旧 `.RV` 必须先经 `LegacyRvMigrator` 转换一次后新版才能打开；老仓 `E:\jst\6418` 保持只读，迁移只从只读副本读取（工具边界与可信输入要求见 [ADR-006](ADR-006-offline-migrator.md)）。
- 模型资产与工程正文分离，可独立版本管理；分发工程时须连同 `models/` 目录一并交付。
- 2027-01-02 补充（不修改本 ADR 原有决策与版本契约）：[ADR-010](ADR-010-vy-package-and-legacy-conversion.md) 在 `.rvproj.json` 版本化 JSON 之上增加 `.VY` 单文件工程包作为工程交付/交换的外层封装（包内 `project.rvproj.json` 仍是本 ADR 的版本化 JSON，不另立工程 schema 版本），并规定旧工程转换入口、运行清单/生产图片保持外置输入与 Studio 无扩展只读边界；旧 `.RV` 仍只经 `LegacyRvMigrator` 离线只读迁移。
