# ADR-005：采用微软原生 WPF + `CommunityToolkit.Mvvm` 轻量工业风样式，并以独立新仓对照只读老仓

- 状态：已接受（Accepted）
- 日期：2026-12-30
- 关联：[AGENTS.md](../../AGENTS.md)、[路线图与阶段验收标准](../00-路线图与阶段验收标准.md)、[ADR-001](ADR-001-wpf-halcon-canvas.md)、[GLOSSARY.md](../../GLOSSARY.md)

本项目有两条相互关联的基础取舍：一是 WPF 控件库选型（微软原生样式自建 vs `HandyControl` 等重型控件库），二是重构仓库策略（新建干净仓库 vs 在老 78 条目解决方案内边拆边改）。前者决定依赖体量与工业风/深浅主题的可控性，后者决定重构期间能否随时拿老程序做**黄金真值**对照。

## 决策

### 1. UI：微软原生 WPF + `CommunityToolkit.Mvvm`，自建轻量现代工业风样式

- 运行时第三方依赖只保留 `CommunityToolkit.Mvvm` 与 `Newtonsoft.Json` 13.0.3（工控机离线包随仓库/离线源交付），不引入 `HandyControl` 等重型第三方 UI 控件库。
- JSON 序列化：`Veyora.Flow` 使用 `Newtonsoft.Json` 13.0.3 读写 `.rvproj.json` 工程文档（与 `AGENTS.md` 一致）；不引入其他 JSON 或序列化框架，运行时代码零 `BinaryFormatter`。
- 按钮、表格、卡片、状态胶囊、实测-限值对照条、A/B 面孔位分布图、强类型数据链接选择器等，全部在 `Veyora.Wpf.Common` 用原生 WPF 样式与控件自建。
- 双主题：`Veyora.Studio.Wpf`（工程师编辑端）为深色视觉工作站；`Veyora.Station6418.Wpf`（产线操作端）为浅色现代工控，支持一键切换深色。主题以 `ResourceDictionary` Token 统一管理，避免全局样式误伤其他窗口。
- 视觉画布沿用 HALCON 18.11 原生 `HSmartWindowControlWPF`（见 [ADR-001](ADR-001-wpf-halcon-canvas.md)），与自建主题无缝融合。

### 2. 仓库：独立新仓 `Veyora`，老仓 `E:\jst\6418` 严格只读对照

- 在 `E:\jst\6418new` 新建干净仓库（远端 `https://github.com/mengq12581/Veyora.git`），包含 10 个工程与 `Veyora.sln`；离线迁移工具按 [ADR-006](ADR-006-offline-migrator.md) 隔离在 `tools/Veyora.LegacyRvMigrator`，不进入产品工程与发布输出（见 [README.md](../../README.md)）。
- 老仓 `E:\jst\6418` 保持原样、**严格只读**：不修改文件、不在其中构建产物、不格式化、不建分支、不提交；仅作为**只读对照老仓**用于算法**黄金真值**裁判、样图来源与旧实现查阅。
- 样图与脱敏验证资产从老仓只读复制到新仓测试资产目录（复制不移动，老仓保持原样）。
- 8 组历史垃圾 / WinForms 第三方 DLL 不进入新仓：`DevZest.WpfDocking*`、`RexUI`、`WinFormsUI`、`SharpDX*`、`gCursor`、`Ookii.Dialogs.WinForms`、`ScintillaNET`、`ScintillaAutoComplete`。
- 老仓在新系统全部验收通过（Phase 5）之前保持完好可用；验收通过后再归档下线。git 只加明确路径、禁止 `git add -A`；未经明确要求不 `git commit` / `git push`。

## 考虑过的替代方案

- **引入 `HandyControl`（或类似重型控件库）**：现成组件多、初期快，但包体偏大、升级与样式覆盖易与自定义深浅主题冲突、高 DPI 下有边角兼容风险，且给工控机离线部署增加隐患；否决。
- **在老 `RexVision.sln` 上原地重构（边拆承重墙边装修）**：78 个条目同时改动会导致老软件长时间打不开、回归全红、无法持续产生黄金真值对照，且新旧 WinForms/WPF 混杂难以清理；否决。
- **复制老仓为副本再改**：会继承 `Sol.mSol`、`BinaryFormatter` 与 WinForms 依赖债，10 工程清晰边界无从建立；否决。

## 后果

- 零第三方 UI 库风险，冷启动最快、内存最低，离线部署干净，深浅主题与工业风完全可控。
- 成本：Phase 2 必须自建基础 MVVM 控件与双主题 Token，并逐项通过演示与截图验收（见[路线图](../00-路线图与阶段验收标准.md) Phase 2 / Phase 3 / Phase 4）。
- 双仓纪律是硬约束：任何对老仓的意外写入都会污染黄金真值基线；每阶段收口需核对 `git -C E:\jst\6418 status` 零改动。
- 项目命名与目录统一使用 **Veyora**：解决方案 `Veyora.sln`，工程 `Veyora.*`，文档与代码中不再使用旧的临时方案名 `Vision6418`。
