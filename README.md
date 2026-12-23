# TestPlatform 自动化测试平台

依据 [纯 C# 类 TestStand 自动化测试框架架构与设计文档](https://docs.google.com/document/d/1RAZ6RJJYFhu9muia7y4nGpdMAhVgUu1SoDhZ5m2rCPM/edit) 实现的 Windows 离线原型。项目名沿用 TestPlatform。开发机仅有 .NET 10 和 11 目标包，采用 .NET 10。运行桌面程序需 .NET 10 Desktop Runtime，构建需支持 .NET 10 的 SDK 和 Windows 桌面目标包。

## 首次运行

1. 从项目根目录运行 `dotnet run --project src/TestPlatform.Desktop -c Release` 启动新版。压缩包内 app/Desktop 为旧版快照。
2. 在「工位看板」输入 SN，按回车或点「开始测试」。模拟源上电，万用表返回 5.02 V，按 4.9～5.1 V 闭区间判定。功率计算结果为 7.53 W，随后模拟断电。两个工位可各自启停。
3. 默认打开「序列编辑」。选中 Setup、Main 或 Cleanup，双击左侧类型追加步骤，选中步骤时插入到其后。底部设置可改名称、模块、限值、条件和表达式。用「编辑」菜单同段移动或删除。文件名旁的 * 表示尚未保存。新文件需在 MainSequence 的 Main 段至少启用一个步骤才能通过检查。要复现失败，在底部「JSON 源码」将 m1 的 inputs 改为 `{"Channel":1,"SimVoltage":5.2}`，点击「执行 → 检查并更新预览」，回到看板运行。预期 m1 共执行三次，跳过 m2，执行 c1，最终 FAIL。关闭时放弃草稿可保留原样。
4. 「报告目录」打开 %LOCALAPPDATA%/TestPlatform/reports。每次运行按唯一 ID 新建 CSV 和 HTML。同 SN 复测不会覆盖历史。看板良率只统计本次启动后返回最终状态的运行，分母含中止及执行错误。

要合并回 D:\TestPlatform，先备份原有的四份模板，再将解压后的根目录内容复制到项目目录。源码入口为 [TestPlatform.sln](TestPlatform.sln)，启动项目为 TestPlatform.Desktop。app 为交付快照，重新构建后的程序在各项目 bin 目录。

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

- 使用 schemaVersion 1.0、唯一 MainSequence、独立 id 和明确的 type。未知字段及未支持的 FlowControl 会被拒绝。OnFail 可选 NextStep、GotoCleanup、Terminate 和同段向前跳至后续步骤的 GotoStep。
- NumericLimit 支持 GELE、GTLT 和 EQ（使用 low）。MultipleNumeric 从 Data["Values"] 读取 double[]，所有通道使用同一限值。StringValue 使用 inputs.Expected 或 Pattern。PassFail 使用插件 Passed。Action 失败需抛异常。
- SequenceCall 的 target 指向同文件子序列，inputs 作为 Parameters，outputMappings 按参数名回写。SyncBarrier 的 target 是汇合点名。Statement 使用 postExpression。输入用 `${Locals.Vout}` 绑定。变量需显式带作用域。
- 支持算术、比较、短路逻辑、分号多语句、赋值与 +=、-=。函数有 Format、Abs、Min、Max、Round、Sqrt、Pow、Len、Trim、Iif。检查器做语法和部分符号校验，类型及插件数据须在运行时复核。

## 当前范围

完成第一阶段模拟闭环，并接入部分第二、三阶段功能。表达式采用本地解析器，WPF 看板和 JSON 编辑器共用一个桌面宿主。尚缺完整流程块、StationGlobals、完整静态类型推导、可视化拖放与调试面板、账户与审计、真实驱动、SQLite/MES 续传、在线热替换及生产部署验收。模拟电源只记录开关状态，不验证电压电流。请勿直接用于产线放行。

参见 [开发指南](AGENTS.md)、[安全审查](SECURITY.md)、[页面规范](design/页面设计规范.md)、[变更记录](changelog/CHANGELOG.md)。
