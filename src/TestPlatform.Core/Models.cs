namespace TestPlatform;

public enum StepType
{
    Action,           // 仅执行动作，不判定 Pass/Fail
    PassFail,         // 布尔结果判定
    NumericLimit,     // 数值上下限判定（GELE / GTLT / EQ 等）
    MultipleNumeric,  // 多通道数组数值判定
    StringValue,      // 字符串精确/正则匹配
    SequenceCall,     // 调用子序列
    Statement,        // 纯表达式赋值与计算步骤（无需调用插件）
    FlowControl,      // If / Else / For / Label / Goto
    SyncBarrier       // 多工位 Batch 汇合点
}
public enum StepStatus { NotRun, Running, Passed, Failed, Skipped, Error, Terminated }
public enum PostActionType { NextStep, GotoStep, GotoCleanup, Terminate }
public sealed class SequenceFile
{
    public const string DefaultEntry = "MainSequence";
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? EntrySequence { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string EntryName => EntrySequence ?? DefaultEntry;
    public string SchemaVersion { get; set; } = "1.0";
    public string Name { get; set; } = string.Empty;
    public Dictionary<string, object?> FileGlobals { get; set; } = new();
    public List<SequenceDefinition> Sequences { get; set; } = new();
}
public sealed class SequenceDefinition
{
    public string Name { get; set; } = "MainSequence";
    public Dictionary<string, object?> Locals { get; set; } = new();
    public List<StepDefinition> Setup { get; set; } = new();
    public List<StepDefinition> Main { get; set; } = new();
    public List<StepDefinition> Cleanup { get; set; } = new();
}
public sealed class StepDefinition
{
    [System.Text.Json.Serialization.JsonRequired] public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    [System.Text.Json.Serialization.JsonRequired] public StepType Type { get; set; }
    public bool Enabled { get; set; } = true;
    public string? Precondition { get; set; }          // 如 "Locals.Voltage > 3.0"
    public string? PreExpression { get; set; }         // 步骤执行前运行（如计数器递增、参数预处理）
    public string? PostExpression { get; set; }        // 步骤执行后运行（如二次计算、写入变量）
    public string? StatusExpression { get; set; }      // 自定义状态判定表达式（覆盖默认限值判定）
    public string? Target { get; set; }
    public string? ModuleKey { get; set; }             // 插件方法唯一标识
    public Dictionary<string, object?> Inputs { get; set; } = new();
    public Dictionary<string, string> OutputMappings { get; set; } = new(); // 输出写入变量
    public LimitSpec? Limits { get; set; }
    public int RetryCount { get; set; } = 0;
    public int TimeoutMs { get; set; } = 10_000;
    public string? LockName { get; set; }              // 共享仪器互斥锁名
    public int LockTimeoutMs { get; set; } = 5_000;
    public PostActionType OnFail { get; set; } = PostActionType.NextStep;
    public string? OnFailTargetStepId { get; set; }
}
public sealed record LimitSpec(
    double? Low, double? High, string Comparison = "GELE", string Units = "");


