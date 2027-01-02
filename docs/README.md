# Veyora 文档索引

> 本页只做导航与链接维护，不替代各文档内容。文档内的日期、口径与状态以各文件为准。

## 主文档

| 文档 | 内容 | 最近更新 |
| --- | --- | --- |
| [00-路线图与阶段验收标准.md](00-路线图与阶段验收标准.md) | 阶段划分、B-0～B-4 门禁、验收标准与门禁变更管理；含 B-1b 首批工作台/工程包、B-1c Studio 节点编辑/手动连线与测试隔离、B-1d 离线调试运行/独立选源与结果回填/流程管理实施记录、B-1 离线阶段收口记录、B-2.0 编辑器事务与公共控件框架、B-2a 5 大核心视觉算子视图与画布圆卡尺及 B-2b 其余 10 个通用算子视图（15/15 全覆盖）与 3 个工程管理弹窗实施记录 | 2027-01-02 |
| [05-开发进度日志.md](05-开发进度日志.md) | 开发进度追加日志（目标、完成内容、决策、依据、验证、遗留）；末条为 B-2b 收尾（其余 10 个通用算子参数编辑器实现 15/15 全覆盖与 3 个工程管理弹窗）提交 | 2027-01-02 |
| [07-当前行为说明.md](07-当前行为说明.md) | 当前软件行为与现场入口说明（B-1b：`.VY` 单文件包、Studio 首批工作台只读保护边界、转换工具、外置输入与独立测试入口；B-1c：工具卡拖入创建、右键顶层节点编辑、手动连线改序须确认、断开连接暂不可用；B-1d：离线调试运行 7 态/首错/历史、右侧独立图像选源与结果回填、流程页签重命名/删除、工程异步可取消 I/O，B-1 离线阶段收口完成；B-2.0：参数浮窗升级为二级宿主容器、双阶段 `@节点ID:端口` 选源与直接值/引用切换控件；B-2a：已注册 5 大核心视觉算子视图、画布圆卡尺/图层显隐样式覆写与 `CreateROI` 6 形状扩展；B-2b：其余 10 个内置通用算子视图全部接入实现 15/15 全覆盖，新增相机/离线通信/流程变量 3 个工程管理弹窗与 `StudioKnownExtensionKeys` 放行 `studio.layout`/`studio.comms`，仅剩 B-2c） | 2027-01-02 |
| [08-Studio交互设计基准.md](08-Studio交互设计基准.md) | Studio B-1 / B-2 独立纯文字交互设计基准：15 张实机图主线、证据五类、稳定编号、B1/B2 基准项、动作反馈 AF、验收清单 AC、待核实 TBD 与首期范围边界；不含实机图、个人路径或手册素材 | 2027-01-01 |

## 架构决策记录（ADR）

| 文档 | 主题 |
| --- | --- |
| [ADR-001-wpf-halcon-canvas.md](adr/ADR-001-wpf-halcon-canvas.md) | WPF + HALCON 画布（已被 ADR-007 修订） |
| [ADR-002-clean-core-and-flow-engine.md](adr/ADR-002-clean-core-and-flow-engine.md) | 纯净内核与流程引擎 |
| [ADR-003-json-project-format.md](adr/ADR-003-json-project-format.md) | JSON 工程格式与离线迁移（2027-01-02 补充关联 ADR-010） |
| [ADR-004-plugin-scope-tier1.md](adr/ADR-004-plugin-scope-tier1.md) | 插件范围（档位 1）与首期工具边界 |
| [ADR-005-native-wpf-theme-and-dual-repo.md](adr/ADR-005-native-wpf-theme-and-dual-repo.md) | 原生 WPF 主题与双仓库约定 |
| [ADR-006-offline-migrator.md](adr/ADR-006-offline-migrator.md) | 离线迁移器边界 |
| [ADR-007-pure-wpf-canvas-without-hcanvas.md](adr/ADR-007-pure-wpf-canvas-without-hcanvas.md) | 纯 WPF 画布（修订 ADR-001） |
| [ADR-008-platform-seam-and-open-tool-contracts.md](adr/ADR-008-platform-seam-and-open-tool-contracts.md) | 平台 Seam 解耦与开放工具契约 |
| [ADR-009-node-identity-and-studio-layout.md](adr/ADR-009-node-identity-and-studio-layout.md) | 节点永久 ID、引用迁移与 Studio 布局/视口数据边界（Pre-B1） |
| [ADR-010-vy-package-and-legacy-conversion.md](adr/ADR-010-vy-package-and-legacy-conversion.md) | `.VY` 单文件工程包、6418 旧工程转换入口与 Studio 无扩展只读边界（B-1b，已批准） |

## 相关入口

- 项目约定：[../AGENTS.md](../AGENTS.md)
- 术语表：[../GLOSSARY.md](../GLOSSARY.md)
- 项目说明：[../README.md](../README.md)

## 仓库外配套交付物

- Studio 图文基准包（仓库外提供，不随仓库携带实机图、个人路径或手册素材）：包含 `FIG-01`～`FIG-15` 实机原图、`REF-01`～`REF-20` 手册参考图、`AUX-01`～`AUX-04` 辅助裁剪、离线目录 HTML、图号索引与校验报告；与 [08-Studio交互设计基准.md](08-Studio交互设计基准.md) 使用同一稳定编号。
