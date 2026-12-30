# LegacyRvMigrator 离线迁移

仅在可信离线机使用。`--baseline` 指向经核验的黄金基线，其中 `sandbox/` 包含老采集器所用的 VisionCore、插件和 HALCON 18.11，`rv-inventory.json` 提供允许读取的 SHA256。不要使用第三方提供的基线或程序集。旧加载器存在执行不可信对象图的风险。工具仅将源文件读入只读内存流，不启动相机、通信或检测流程。禁止将旧库拷入产品目录。

在仓库根目录以 PowerShell 7 运行，确保输出目录与输入隔离。批量模式只读取指定目录第一层，遇到未知输入、未知模块或块不匹配时返回 1，并保留之前已成功写出的文件。参数错误返回 2。再次运行会覆盖同名输出。

```powershell
$b = 'E:\jst\6418-bot-work\golden-baseline'
$env:TEMP = $env:TMP = 'E:\jst\6418-bot-work\tmp'
New-Item -ItemType Directory -Force $env:TEMP | Out-Null
dotnet build Veyora.sln -c Release -p:Platform=x64
$tool = '.\tools\Veyora.LegacyRvMigrator\bin\x64\Release\net48\Veyora.LegacyRvMigrator.exe'
& $tool --input "$b\sandbox" --output "$b\migrated-rvproj" --baseline $b
& $tool --input "$b\sandbox\6418-demo.RV" --output "$env:TEMP\demo.rvproj.json" --baseline $b
$env:VEYORA_BASELINE = $b
dotnet test Veyora.sln -c Release -p:Platform=x64 --no-build
```

## v1 字段约定

`ProjectJson.Read<StationData>` 和 `ProjectJson.Write` 处理 UTF-8 文件正文。根字段 `schemaVersion` 为整数 1。`Flows` 中每项按 `Nodes` 顺序保存。`Condition` 含 `Then`、`Else` 和可选 `ElseMarker`（保留旧否则的条件与启用状态），`Loop` 含 `Body`。闭合符不落盘。`Variables` 以 Numbers、Integers、Flags、Text 分表保存初值。赋值节点 `Assign` 保留操作数链接和运算符。

`Kind` 标识算子。`Parameters` 是区分大小写的 JSON 参数对象，保留链接、字符串常量与数字的类型。Camera 保存逻辑相机及离线文件选择，Matching 保存搜索区、模板区、基准及匹配参数，PositionCorrection 保存参考系和偏移上限，MeasureCircle 保存输入圆与卡尺，BuildPp 保存两点链接，CreateROI 保存几何参数，LumaCheck 保存区域和亮度范围。MeasureCalib、CalibCoord 的参数对象可承载标定数据，`CalibrationRef` 指向标定配置。当前迁移器仅映射已有的标量、点表和坐标数组，尚未提取旧 HALCON 标定矩阵。矩阵提取与数值对照留待取得含标定节点的可信样本后扩展。ScrewResult 对应 `Station.Settings`，其中 Geometry 和 Silver 通过节点名引用条件阈值。`Station.Recipe` 允许为空，`OtherRecipes` 保留 null 与空列表差异。`Points` 按 Face 和 Hole 字符串定位，覆盖顺序为孔位、产品、工程。`Rim` 使用图像原始精度。

`ModelPath` 相对工程所在目录，必须连同 `models/` 交付。旧路径统一为正斜杠，保留从 artifacts 开始的相对路径，其他绝对路径只取末段。现场需重新绑定图片、清单和目录，工具不复制图片。`ProductName`、`Version`、`Position`、`Label`、`Key` 等显示派生值和检测输出不入档。五份实测工程含两层 IF，均无 IFElse、For 或标定节点。合成测试覆盖分支、循环和十类参数往返，超出可信清单的实机文件需单独验证。
