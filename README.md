# TestPlatform 自动化测试平台

依据 [纯 C# 类 TestStand 自动化测试框架架构与设计文档](https://docs.google.com/document/d/1RAZ6RJJYFhu9muia7y4nGpdMAhVgUu1SoDhZ5m2rCPM/edit) 实现的 Windows 离线原型。项目名沿用 TestPlatform。开发机仅有 .NET 10 和 11 目标包，采用 .NET 10。运行桌面程序需 .NET 10 Desktop Runtime，构建需支持 .NET 10 的 SDK 和 Windows 桌面目标包。

## 首次运行

1. 从项目根目录运行 `dotnet run --project src/TestPlatform.Desktop -c Release` 启动新版。压缩包内 app/Desktop 为旧版快照。
2. 默认打开序列编辑器，工程文件后缀统一为 `.gkproj`（内部仍为 JSON 格式）。「文件 → 打开」支持多选，也可以用 Ctrl+N 新建。标签上的 * 表示草稿未保存。Ctrl+S 保存当前文件，Ctrl+Shift+S 另存为，Ctrl+W 关闭当前标签。各文件独立保留草稿、选择及校验结果。
3. 拖动窗格标题可在主窗口编辑区内悬浮或重新停靠。移动主窗口时浮窗跟随，缩小编辑区时浮窗自动收回到边界内。图钉切换自动隐藏，× 关闭窗格。在「视图 → 窗格名」下显示或锁定位置。「视图 → 恢复默认布局」解除锁定并恢复五个窗格。所有文件共用本次会话的布局。
4. 选中 Setup、Main 或 Cleanup，双击可用的步骤类型追加步骤。Tests 下的四种测试、根目录的 Action、Sequence Call、Statement、Label、Message Popup、Flow Control 下的全部 14 种步骤，以及 Synchronization 下的 Rendezvous、Queue、Notification、Wait 均可插入。开块步骤自动配对 End，Select 自动配对 Case 与 End，步骤树按块层级自动缩进。步骤树支持右键菜单（剪切/复制/粘贴/克隆/上下移/删除/断点 F9/Run Mode 切换）。变量树支持 Locals、FileGlobals 与持久化 StationGlobals 的可视化新建、编辑与删除。步骤属性可改名称、模块、限值、RunMode、OnFail、重试、超时、共享锁、输入参数、输出映射、流程参数和表达式。直接修改 JSON 后按 F7 重建预览。入口序列的 Main 段至少要有一个启用步骤。
5. 选择过程模型（Sequential / Parallel / Batch）与 1 至 4 个工位，按 F5，确认每个工位的 SN 后进入产线运行界面（显示 `UUT1`、`Passed/Failed/Total/FPY`、`Barcode`、`Time`、`Result`、`NO/STEP/SPEC/VALUE/UNIT/RESULT` 列表、进度条与状态横幅）。`Barcode` 禁止回车直接启动测试，SN 可通过 `PreUUT` 回调写入 `Parameters.UutSerialNumber` 动态读取；单工位开始/停止按钮仅在启动参数带 `--debug` 或 `--admin` 时显示启用。单工位支持断点与右侧 Watch 面板；Batch 模式自动创建共享汇合点。
6. 默认示例 `PowerBoard_FT.gkproj` 测得 5.02 V，限值 4.9～5.1 V。步骤属性包含「显示在运行面板中」（`showInRunPanel`）：默认 `SequenceCall` 与 4 种测试步骤显示，`FlowControl` 固定不显示且禁用修改。
7. 「执行 → 报告目录」打开 %LOCALAPPDATA%/TestPlatform/reports。报告引擎通过异步 `ResultPipeline` 与可插拔 `IReportGenerator`（内置 `CsvReportGenerator`、`HtmlReportGenerator`）输出与运行面板一致的报告：CSV 头部包含 `SN`、`Socket`、`Sequence`、`StartTime`、`EndTime`、`Duration(s)`、`Result`，正文为 `NO,STEP,SPEC,VALUE,UNIT,RESULT`。

源码入口为 [TestPlatform.sln](TestPlatform.sln)，启动项目为 TestPlatform.Desktop。首次构建需还原 AvalonDock 及其 VS2013 主题依赖，构建输出在各项目 bin 目录。

## 序列列表右键菜单

- 右键选中序列。New Sequence 新建子序列，Run 加序列名表示单独运行该序列，本次重测沿用该入口。F5 和新版命令行始终使用文件入口。单独运行不执行调用方的 Setup 和 Cleanup，也不提供调用方参数。选中序列需有启用的 Main 步骤，仍须通过整份文件检查。
- 序列列表获得焦点后支持 Ctrl+X、Ctrl+C、Ctrl+V、Delete 和 F2。入口不能剪切、复制或删除。被调用的子序列不能剪切或删除。重命名同步更新同文件的调用目标。
- 剪贴板仅在当前程序内共享。跨文件粘贴会复制被调用的序列并自动处理重名，不复制 FileGlobals 或插件。粘贴后请按 F7 检查，并复核目标文件的全局变量值。
- Advanced 支持排序和创建副本。Sequence Properties 可查看子序列统计和调用方并修改名称。Display Hierarchy Using 可切换调用方和被调用方，双击层级中的序列定位。View 和 Columns 调整紧凑显示、表头、入口标记及步骤数。
- Sequence File Callbacks 列出 10 个 Engine Callback 和 20 个 Model Callback。勾选创建序列，取消勾选会移除对应序列，含步骤或变量时需确认。入口和被引用序列不可移除。新建时输入已有回调名会定位原序列。
- 运行时按回调名称匹配，忽略大小写。无需添加 Sequence Call。旧文件中的同名序列也会自动执行，已有的显式调用仍会额外执行一次，运行前请复核。入口改名后仍占用 MainSequence 角色。
- 入口改名时写入可选字段 `entrySequence`，改回 MainSequence 时移除。旧文件无需迁移。旧版程序会拒绝含该字段的文件。此类文件请使用本次构建的桌面程序或 `dotnet run --project src/TestPlatform.Cli -c Release -- 文件路径 SN 1 check`。

## 回调执行范围

每次工位运行独立调度。默认入口执行一次 UUT 循环，按顺序触发已定义的同名序列。以下是本平台对截图中回调的映射。

- 准备阶段依次为 SequenceFileLoad、ModelOptions、ModelPluginConfiguration、ModelPluginOptions、ReportOptions、DatabaseOptions、ProcessSetup、PreUUTLoop、PreUUT、GetReportFilePath、ModifyReportHeader、PreMainSequence。
- 入口完成后依次为 PostMainSequence、SequenceFilePostResults、ModifyReportFooter、TestReport、LogToDatabase、PostUUT、PostUUTLoop、ProcessCleanup、SequenceFileUnload。准备失败时跳过入口和 PostMainSequence。独立运行子序列时使用 SequenceFilePreInteractive 和 SequenceFilePostInteractive，保留快照加载、结果和卸载事件。
- 启用步骤的每次尝试触发 SequenceFilePreStep、SequenceFilePostStep，按结果触发 SequenceFilePostStepFailure 或 SequenceFilePostStepRuntimeError，再触发 SequenceFilePostResultListEntry。模型运行还会调用 ModifyReportEntry。回调内的步骤及其子调用不再触发步骤回调。
- 回调拥有独立 Locals，共享本次运行的 FileGlobals。可读 Parameters.SequenceName、Section、StepId、StepName、Attempt、Status。失败和错误进入最终判定。打开文件、保存和检查不触发回调。
- 这些名称用于运行用户定义的步骤。报告、数据库及插件相关回调不自动修改报告模板、路径或部署数据库。当前不加载 NI 的 .seq 模型。

## 命令行

在解压根目录运行 PowerShell。参数依次为文件、SN、工位数、模式。工位编号从 0 开始，多个工位自动追加 SN 后缀。Ctrl+C 请求取消。退出码 0 表示通过，1 表示未通过，2 表示启动、配置或写入异常。报表位于当前目录 reports。

~~~powershell
.\app\Cli\TestPlatform.Cli.exe
.\app\Cli\TestPlatform.Cli.exe .\samples\PowerBoard_FT.seq.json PCB 1 check
.\app\Cli\TestPlatform.Cli.exe .\samples\PowerBoard_FT.seq.json PCB 2 parallel
.\app\Cli\TestPlatform.Cli.exe .\samples\Batch.seq.json LOT 2 batch
~~~

共享锁会使测量排队。示例每次读数延迟 500 ms，锁等待默认 5 秒。大量工位共用 DMM_01 时需评估排队时间和超时。批次模式在指定 SyncBarrier 处等待所有工位，最终等待整组结束。

## 序列约定

- 使用 schemaVersion 1.0、唯一序列名称、独立 id 和明确的 type。未知字段会被拒绝。OnFail 可选 NextStep、GotoCleanup、Terminate 和同段向前跳至后续步骤的 GotoStep（禁止跳入未激活的循环或 Select 块）。
- FlowControl 通过可选字段 `flow` 配置 `kind`（14 种）及对应参数：`If`/`ElseIf`/`While`/`DoWhile`/`Select`/`Case` 使用 `condition`（默认 Case 设 `isDefault: true`）；`For` 使用 `initExpression`、`condition`、`incrementExpression`；`ForEach` 使用 `collectionExpression`、`itemVariable` 与可选 `indexVariable`；`SweepLoop` 使用 `variable`、`startExpression`、`stopExpression`、`stepExpression`；`Goto` 使用 `target` 指向本段步骤 id，可配合根级 `Label` 步骤作为锚点。循环与 `Goto` 默认最大次数 10000（可用 `maxIterations` 覆盖，范围 1..1000000），超限或零步长报错并执行 Cleanup。独立演示序列见 `samples/FlowControl_Demo.seq.json`。
- NumericLimit 支持 GELE、GTLT 和 EQ（使用 low）。MultipleNumeric 从 Data["Values"] 读取 double[]，所有通道使用同一限值。StringValue 使用 inputs.Expected 或 Pattern。PassFail 使用插件 Passed。Action 失败需抛异常。
- SequenceCall 的 target 指向同文件子序列，inputs 作为 Parameters，outputMappings 按参数名回写。SyncBarrier 的 target 是汇合点名。Statement 使用 postExpression。输入用 `${Locals.Vout}` 绑定。变量需显式带作用域。
- 支持算术、比较、短路逻辑、分号多语句、赋值与 +=、-=。函数有 Format、Abs、Min、Max、Round、Sqrt、Pow、Len（支持字符串与数组）、Trim、Iif。检查器做语法和部分符号校验，类型及插件数据须在运行时复核。

## 当前范围

完成第一阶段模拟闭环，并接入部分第二、三阶段功能。表达式采用本地解析器，WPF 测试列表和序列编辑器共用一个桌面宿主。尚缺完整流程块、StationGlobals、完整静态类型推导、步骤拖放与调试面板、账户与审计、真实驱动、SQLite/MES 续传、在线热替换及生产部署验收。模拟电源只记录开关状态，不验证电压电流。请勿直接用于产线放行。

参见 [开发指南](AGENTS.md)、[安全审查](SECURITY.md)、[页面规范](design/页面设计规范.md)、[变更记录](changelog/CHANGELOG.md)。
