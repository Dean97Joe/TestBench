# TestPlatform 开发指南

适用于 [TestPlatform.sln](TestPlatform.sln)。默认中文交流，交付时按原始编号说明完成范围、验证证据和遗留项。先读 [README](README.md) 和 [最近变更](changelog/CHANGELOG.md)。改动 WPF 时核对 [页面设计规范](design/页面设计规范.md)，涉及执行、插件、权限和报告时核对 [安全审查](SECURITY.md)。

## 按任务定位

| 任务 | 入口 | 回归重点 |
| --- | --- | --- |
| 序列及版本 | [模型](src/TestPlatform.Core/Models.cs)、[读入](src/TestPlatform.Core/SequenceJson.cs) | 保留 1.0 字段语义，检查重复 ID、循环调用、目标及异常限值 |
| 表达式 | [解析器](src/TestPlatform.Expressions/Expressions.cs) | 只读路径、作用域、白名单、缓存隔离、条件返回类型 |
| 生命周期 | [执行器](src/TestPlatform.Engine/ExecutionEngine.cs) | Setup 异常、重试恢复、取消、子序列 Cleanup 和清理失败 |
| 并发调试 | [同步原语](src/TestPlatform.Engine/Sync.cs)、[工位](src/TestPlatform.Engine/Station.cs) | 等锁取消、锁超时、汇合点轮次、暂停中止、相同 SN |
| 插件与资源 | [契约](src/TestPlatform.Abstractions/Contracts.cs)、[加载器](src/TestPlatform.Plugins/Registry.cs)、[资源池](src/TestPlatform.Instruments/InstrumentPool.cs) | 契约复用、模块名冲突、异步复位、连接失败释放 |
| 报告 | [结果总线](src/TestPlatform.Reporting/Results.cs) | 每次尝试可追溯、写盘异常、消费完再退出 |
| 用户入口 | [桌面](src/TestPlatform.Desktop/MainWindow.xaml.cs)、[命令行](src/TestPlatform.Cli/Program.cs) | 两端使用同一引擎，检查草稿快照、并行启停和退出码 |

## 扩展与维护

1. 新增步骤时一起更新 StepType、解析约束、执行和判定逻辑、示例、说明与 [测试](tests/TestPlatform.Tests/EngineTests.cs)。运行前检查不得调用步骤。Core、Engine 保持无桌面依赖。
2. 新模块只引用 Abstractions，参考 [模拟插件](plugins/TestPlatform.Demo/Steps.cs)。在宿主输出目录按 plugins/程序集名/程序集名.dll 部署依赖，重启加载。实例在工位间复用，调用状态放入本次上下文。禁止静态保存当前 SN。
3. 使用独立副本验证文件写入，保留原始序列和草稿。不修改生成目录。操作或格式变化同步 README，界面变化更新设计页。按日期倒序记录实际验证，不搬用其他项目验收结果。

## Git 提交

每次完成修改（含文档修改）后，先执行与改动相关的验证，再检查 Git 状态和差异，仅暂存本次任务的改动。核对暂存内容后，必须在交付前执行 `git commit`，用简明的提交信息说明变更。保留用户已有的改动和暂存内容。交付时报告提交短哈希和验证结果。若提交失败，说明原因及未提交的内容。未经用户要求不推送到远程仓库。

## Windows 离线验证

从源码根目录运行。首次还原测试依赖需要 NuGet 或现成本地缓存。下列测试直接调用 xUnit 用例，不依赖 testhost 通信。

~~~powershell
dotnet build TestPlatform.sln -c Release
if ($LASTEXITCODE) { throw '构建失败' }
dotnet tests/TestPlatform.Tests/bin/Release/net10.0/TestPlatform.Tests.dll
if ($LASTEXITCODE) { throw '离线检查失败' }
dotnet src/TestPlatform.Desktop/bin/Release/net10.0-windows/TestPlatform.Desktop.dll --smoke
if ($LASTEXITCODE) { throw '窗口初始化失败' }
~~~

窗口自检只构造窗口并执行初始布局。人工验收覆盖焦点、缩放、弹窗和同时运行。增加其他测试类时同步扩展 [离线入口](tests/TestPlatform.Tests/Offline.cs)，当前只枚举 EngineTests。
