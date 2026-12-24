# TestPlatform 更新日志

[运行说明](../README.md) · [开发指南](../AGENTS.md) · [安全审查](../SECURITY.md) · [界面规范](../design/页面设计规范.md)

## 2026-12-24 · 软件检查更新、自动覆盖重启与 GitHub Releases 流水线

- **统一版本与更新引擎**：在 `Directory.Build.props` 定义语义版本号 `1.0.0`；在 `TestPlatform.Core/Updater/UpdateService.cs` 实现 GitHub Releases (`Dean97Joe/TestBench`) 检查、zip 下载、SHA256 强制校验与外部 PowerShell 覆盖重启脚本生成。
- **桌面端集成**：在「帮助」菜单新增「检查更新…」弹窗与「启动时自动检查更新」开关；离线环境静默忽略不弹窗，运行测试期间禁止触发更新。
- **自动发布流水线**：新增 `.github/workflows/release.yml`，推送 `v*` 标签时自动构建、跑通离线测试、打包 `win-x64` zip 并生成 `SHA256SUMS.txt` 发布至 GitHub Releases。
- Release 构建 0 警告、0 错误，54 项离线检查全部通过，桌面 `--smoke` 退出码 0。

## 2026-12-24 · 解决方案按功能分目录与全局主题管理

- **解决方案与源码分层整理**：在 `TestPlatform.sln` 中新增 5 个 Solution Folders（`01. Core & Contracts`、`02. Runtime & Services`、`03. Applications`、`04. Plugins`、`05. Tests`）；将 `TestPlatform.Core`、`TestPlatform.Engine`、`TestPlatform.Desktop`、`TestPlatform.Tests` 内部源码按功能归入子目录（如 `Shell/`、`Editor/`、`Runner/`、`Themes/`、`Execution/`、`Synchronization/` 等），保持命名空间与行为兼容。
- **全局主题文件**：新增 `src/TestPlatform.Desktop/Themes/AppTheme.xaml` 集中管理全局色板、画刷与控件样式，在 `Program.cs` 启动时合并加载，`MainWindow`、`SequenceEditor`、`StationView` 统一引用主题资源。
- Release 构建 0 警告、0 错误，50 项离线检查全部通过，桌面 `--smoke` 与 `--smoke --debug` 均退出码 0。

## 2026-12-24 · .gkproj 工程后缀、产线运行面板、ShowInRunPanel 与结构化报告引擎

- **工程后缀迁移**：序列工程文件后缀全面切换为 `.gkproj`（仍采用 JSON 存储），同步迁移 `samples/` 下三份示例及桌面打开/保存筛选器。
- **步骤属性 `ShowInRunPanel`**：新增「显示在运行面板中」属性；默认 `SequenceCall`（进入子序列时输出 `----------<名称>` / `Done` 分组行）及 4 种测试步骤显示，`Action`/`Statement`/`Wait` 等默认不显示，`FlowControl` 固定不显示且禁用修改。
- **产线级运行界面与权限控制**：按产线参考图重构 `StationView`，包含 `UUT` 工位标、独立 `Passed/Failed/Total/FPY` 统计、`Barcode`（禁止回车启动，支持 `PreUUT` 回调改写 `Parameters.UutSerialNumber`）、实时 `Time` 秒表、`Result` 大色块、`NO/STEP/SPEC/VALUE/UNIT/RESULT` 列表（结果列整格红绿着色）、进度条与底部状态横幅。单工位启停按钮仅在 `--debug` 或 `--admin` 启动时显示启用。
- **结构化报告引擎**：在 `TestPlatform.Reporting` 抽象 `ReportDocument` 与可插拔 `IReportGenerator`（`CsvReportGenerator`、`HtmlReportGenerator`），CSV 头部写入 `SN`/`Socket`/`Sequence`/`StartTime`/`EndTime`/`Duration(s)`/`Result`，正文与运行面板多列列表框完全对齐。
- Release 构建 0 警告、0 错误，50 项离线检查全部通过，桌面 `--smoke` 与 `--smoke --debug` 及三份 `.gkproj` 示例 CLI 运行均退出码 0。

## 2026-12-24 · TestStand 核心能力体系升级（变量、调试器、过程模型与内置同步步骤）

- **工作站全局变量与变量编辑器**：新增持久化线程安全 `StationGlobalsStore`（`StationGlobals.*` 作用域读写与静态检查）；桌面变量树支持 `Locals`、`FileGlobals`、`StationGlobals` 可视化新建、双击/右键编辑与删除；新增 `Ctrl+S` 直接保存。
- **步骤执行选项与编辑增强**：新增 `StepRunMode`（`Normal`/`Skip`/`ForcePass`/`ForceFail`）；步骤属性面板补齐 `OnFail`、`RetryCount`、`TimeoutMs`、`LockName`、`PreExpression`、`StatusExpression` 及 `Inputs`/`OutputMappings` 键值编辑器；步骤树新增右键菜单与快捷键（Cut/Copy/Paste/Duplicate/RunMode/Toggle Breakpoint F9）。
- **交互调试器与过程模型**：增强 `DebugController` 支持断点停驻、`StepOver`、`StepInto`、`StepOut`、`Continue` 与实时变量快照；桌面测试页新增调试工具栏、断点红点标记、右侧实时变量监视（Watch）面板以及 `Sequential`/`Parallel`/`Batch` 过程模型切换。
- **内置实用与同步步骤**：新增 `Wait`、`MessagePopup`（桌面端模态按钮弹窗，CLI/无 UI 返回默认按钮）、`Notification`（`Set`/`Clear`/`Wait`）、`Queue`（`Enqueue`/`Dequeue`/`Flush`）并在面板启用 `Rendezvous`。
- Release 构建 0 警告、0 错误，46 项离线检查全部通过，桌面 `--smoke` 自检与三份示例（PowerBoard_FT、Batch、FlowControl_Demo）CLI 运行均退出码 0。

## 2026-12-23 · Flow Control 14 种流程步骤与 Label

- 接入全部 14 种 Flow Control 步骤（If、Else、Else If、Select、Case、For、For Each、While、Do While、Sweep Loop、Break、Continue、Goto、End）及根级 Label 步骤，支持编辑、静态校验、执行、保存与重开。保留 schemaVersion 1.0 向后兼容，新增可选 `flow` 字段与共享段级块结构校验 `FlowGraph`，扩展表达式 `Len` 支持数组并静态校验流程字段。
- 桌面端启用 14 项 Flow Control 与 Label，开块自动配对 End，Select 自动配对 Case 与 End；步骤树按嵌套深度缩进显示，属性面板按子类型展示专用配置且禁止单独禁用结构步骤；删除被跳转引用的步骤时提示。新增独立示例 `samples/FlowControl_Demo.seq.json`。
- Release 构建 0 警告、0 错误，35 项离线检查（原 23 项 + 新增 12 项 FlowControlTests）全部通过，桌面 `--smoke` 自检退出码 0，CLI 双工位并行运行 `samples/FlowControl_Demo.seq.json` 全部通过并退出码 0。
- 待人工复核桌面端实际鼠标双击插入、嵌套编辑与 F5 实时运行表现；未进行实机或 NI 兼容性验收。

## 2026-12-23 · 回调选择、同名绑定和序列行配色

- 支持 10 个引擎回调及 20 个模型回调。新建、改名、导入时按名称自动绑定。用户行浅蓝、回调行绿色、选中行深蓝。按工位运行快照调度，含错误与清理阶段，具体映射见 README。
- Release 构建无警告或错误，23 项离线检查和窗口自检通过。隔离 WPF 副本验证 30 个选项、取消不改稿、入口保护、同名复用、移除确认、保存重开、改名和失焦选中色。新增测试覆盖回调顺序、失败重试、异常、清理、变量和独立运行。
- 未进行实机或 NI 兼容性验收。旧文件的同名序列会自动执行，请先复核已有显式调用。

## 2026-12-23 · 序列列表右键菜单与单独运行

- 支持新建、独立运行、应用内跨文件剪贴板、删除、改名、排序、创建副本、属性、层级、视图和列设置。入口和被调用序列受保护，改名同步调用目标。回调通过入口 Setup 或 Cleanup 中的显式序列调用配置。
- 旧文件默认入口仍为 MainSequence。改名后保存可选 entrySequence 字段，旧程序无法读取含此字段的文件。右键单独运行不更改文件入口，不执行调用方的初始化或清理，拒绝依赖调用方参数的直接运行。
- Release 构建 0 警告、0 错误，18 项离线检查通过，桌面窗口自检与新版 CLI 读取改名副本均退出 0。临时 WPF 副本验证菜单状态、剪切粘贴、改名引用、保存重开、回调添加、F2、层级窗口、显示步骤数、移动、跨文件依赖重名和选中序列模拟执行。
- 待人工复核实际鼠标右击、系统剪贴板快捷键焦点、删除确认和多屏弹窗。未连接实机。Flow Control 尚未接入。

## 2026-12-23 · 步骤类型目录

- 按参考图排列 33 个步骤条目，增加 User Defined Steps 预留文件夹。保留原有 7 种可插入类型，其他 26 项灰显并提示。未改动执行器、序列格式及示例。
- Release 构建 0 警告、0 错误，16 项离线检查和窗口自检通过。隔离 WPF 副本验证根节点顺序、条目去重、7 种类型按序插入、灰显条目不改草稿、新文件目录及自定义文件夹初始状态，并核对展开渲染。
- 后续需单独实现预留类型的编辑、验证和执行，自定义步骤注册尚未接入。

## 2026-12-23 · 限制编辑浮窗移动范围

- 浮窗只能在主窗口停靠区内移动和缩放。主窗口移动时浮窗跟随，停靠区变小时自动调整浮窗大小与位置。
- Release 构建 0 警告、0 错误，16 项离线检查通过，窗口自检退出码 0。隔离副本在 200% 缩放下验证移动与缩放消息、四边越界、主窗口移动与缩小、主窗口及浮窗最大化和还原。五窗格停靠及测试界面返回回归通过。
- 待人工复核鼠标拖动手感和主窗口跨不同缩放比例显示器时的表现。

## 2026-12-23 · 多文件停靠工作区与按工位分列的测试记录

- 桌面端引入 AvalonDock。默认显示步骤类型、序列列表、步骤树、变量树和步骤属性，支持锁定、关闭、自动隐藏、浮动和恢复布局。多文件独立保留草稿与选择。
- 移除编辑和看板切换按钮。工具栏选择 1 至 4 个工位，按 F5 校验并确认 SN 后进入测试列表。运行期间收起编辑区和浮窗，清理结束可返回。
- Release 构建 0 警告、0 错误，16 项离线检查通过，窗口自检退出码 0。临时 WPF 副本验证五窗格状态切换与恢复、文件切换、无效草稿保留及拒绝运行、另存冲突、保存重读、新文件插入、取消启动、单站运行、双站同 SN 隔离、四站中止其中一站并完成清理。检查了 1340 × 820 和 960 × 620 渲染。
- 待人工复核跨屏拖动、150% 缩放、实际扫码和系统文件对话框。仅离线模拟，未连实机。

## 2026-12-23 · 多窗格序列编辑器

- 默认打开浅色编辑器，支持新建、插入、同段移动、删除、子序列、变量查看和基本步骤设置。保留 JSON 与工位看板。
- Release 构建、16 项离线检查及窗口初始化通过。临时 WPF 验证入口检查新建、插入、改名、改限值、上移、新增子序列及草稿重新解析，渲染编辑器和看板。未改示例。待人工复核高缩放、鼠标操作和保存对话框。

## 2026-12-23 · 工位看板与序列编辑器

- 顶部切换页面，双工位独立启停，执行记录分列显示。编辑器增加只读步骤属性及未保存标记。
- Release 构建、16 项离线检查及窗口初始化通过。临时 WPF 验证入口渲染 960 × 620 两页，同 SN 双工位模拟均通过，记录 10 条。报告写入临时目录。
- 待复核 150% 缩放、人工扫码、取消与关闭交互。未连接实机。

## 2026-12-23 · 首版模拟执行与离线验证

- 建立 11 个 C# 项目。序列 JSON、执行器、表达式、仪器池、插件和报告独立分层。WPF 双工位看板和 CLI 共用 Station，提供 PowerBoard 和 Batch 示例。
- 支持三段执行、子序列传参与回写、前后表达式、失败重试、超时、协作取消、锁和批次汇合点。结果队列异步生成 CSV 与 HTML。按运行 ID 隔离重复 SN。
- 参照原项目模板重写本项目开发、安全、界面和变更记录。模板中的历史测试结论、外部模块和账号能力未沿用。
- Windows、SDK 11.0.101、目标 net10.0 / net10.0-windows。Release 构建使用本机 NuGet 缓存，0 警告、0 错误。常规 VSTest 在 90 秒内未连上 testhost，改用同程序集进程内入口，16 项通过。
- 已测正常输出及格式化、异常清理、取消和断点取消、超时、失败跳转、重试恢复、清理失败后继续、三个表达式拒绝场景、锁超时、重复汇合、重复 SN 并行报告、递归拒绝和子序列回写。CLI 单站示例与双站 Batch 通过，WPF --smoke 初始化与布局退出码 0。
- 未验证鼠标键盘交互、实机、长期负载及生产部署。未实施权限审计、SQLite/MES、完整流程控制及图形步骤编辑。详见 README。

后续按日期倒序记录操作入口、可见效果、兼容影响、实际命令、结果与未测范围。区分文档核对、离线验证、驱动连通、实机读写和现场验收。
