using System.Text.Json;
using System.Text.Json.Serialization;
namespace TestPlatform;

public static class SequenceJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(null, false) }
    };
    public static string Sample => Path.Combine(AppContext.BaseDirectory, "PowerBoard_FT.gkproj");
    public static SequenceFile Parse(string json)
    {
        var file = JsonSerializer.Deserialize<SequenceFile>(json, Options) ?? throw new InvalidDataException("空序列");
        if (file.SchemaVersion != "1.0") throw new InvalidDataException("要求序列版本 1.0");
        var names = new Dictionary<string, SequenceDefinition>();
        foreach (var sequence in file.Sequences)
            if (string.IsNullOrWhiteSpace(sequence.Name) || !names.TryAdd(sequence.Name, sequence))
                throw new InvalidDataException("序列名称为空或重复 " + sequence.Name);
        if (!names.TryGetValue(file.EntryName, out var entry)) throw new InvalidDataException("缺少入口序列 " + file.EntryName);
        SequenceCallbacks.Bind(file);
        if (!entry.Main.Any(s => s.Enabled)) throw new InvalidDataException("入口序列 Main 需要至少一个启用步骤");
        HashSet<string> visiting = [], visited = [];
        void CheckCalls(string name)
        {
            if (visiting.Count >= 24 || !visiting.Add(name)) throw new InvalidDataException("子序列递归或过深 " + name);
            var node = names[name];
            foreach (var call in node.Setup.Concat(node.Main).Concat(node.Cleanup).Where(s => s.Type == StepType.SequenceCall))
                if (!visited.Contains(call.Target!)) CheckCalls(call.Target!);
            visiting.Remove(name);
            visited.Add(name);
        }
        foreach (var seq in file.Sequences)
        {
            HashSet<string> ids = [];
            foreach (var section in new[] { seq.Setup, seq.Main, seq.Cleanup })
            {
                foreach (var s in section)
                {
                    if (!ids.Add(s.Id) || string.IsNullOrWhiteSpace(s.Id) || string.IsNullOrWhiteSpace(s.Name)) throw new InvalidDataException("重复 ID 或缺名称 " + s.Name);
                    if (s.TimeoutMs <= 0 || s.LockTimeoutMs <= 0 || s.RetryCount is < 0 or > 100) throw new InvalidDataException("超时或重试次数无效 " + s.Name);
                    if (s.Type == StepType.FlowControl)
                    {
                        if (s.Flow == null) throw new InvalidDataException("FlowControl 缺少 flow 配置 " + s.Name);
                        if (s.ShowInRunPanel == true) throw new InvalidDataException("FlowControl 步骤不允许显示在运行面板: " + s.Name);
                        if (FlowGraph.IsStructuralMidOrEnd(s.Flow.Kind) && s.RunMode == StepRunMode.Skip)
                            throw new InvalidDataException($"结构步骤 {s.Flow.Kind} 不允许设为 Skip: {s.Name}");
                        if (!string.IsNullOrWhiteSpace(s.ModuleKey) || s.Limits != null || s.OutputMappings.Count > 0 || !string.IsNullOrWhiteSpace(s.LockName) || s.RetryCount > 0)
                            throw new InvalidDataException("FlowControl 不允许配置模块、限值、输出映射、锁或重试 " + s.Name);
                    }
                    else if (s.Flow != null) throw new InvalidDataException("非 FlowControl 步骤不允许配置 flow " + s.Name);
                    if (s.Type == StepType.Label && (!string.IsNullOrWhiteSpace(s.ModuleKey) || s.Limits != null || s.OutputMappings.Count > 0 || !string.IsNullOrWhiteSpace(s.LockName) || s.RetryCount > 0))
                        throw new InvalidDataException("Label 不允许配置模块、限值、输出映射、锁或重试 " + s.Name);
                    if (s.Type is StepType.Wait or StepType.MessagePopup or StepType.Notification or StepType.Queue
                        && (!string.IsNullOrWhiteSpace(s.ModuleKey) || s.Limits != null || s.RetryCount > 0))
                        throw new InvalidDataException($"{s.Type} 不允许配置模块、限值或重试 " + s.Name);
                    if (s.Type is StepType.Notification or StepType.Queue && (string.IsNullOrWhiteSpace(s.Target) || !string.IsNullOrWhiteSpace(s.LockName)))
                        throw new InvalidDataException($"{s.Type} 需提供名称且禁止持锁 " + s.Name);
                    if (s.Type == StepType.SequenceCall && (!names.ContainsKey(s.Target ?? "") || s.LockName != null)) throw new InvalidDataException("子序列目标无效或调用层持锁");
                    if (s.Type == StepType.SyncBarrier && (string.IsNullOrWhiteSpace(s.Target) || s.LockName != null)) throw new InvalidDataException("汇合点需提供名称且禁止持锁");
                    if (s.Type is StepType.NumericLimit or StepType.MultipleNumeric && s.StatusExpression == null)
                    {
                        var l = s.Limits ?? throw new InvalidDataException(s.Name + " 缺限值");
                        if (l.Low == null || l.Comparison is not ("GELE" or "GTLT" or "EQ") || l.Comparison != "EQ" && (l.High == null || l.High < l.Low))
                            throw new InvalidDataException("限值无效 " + s.Name);
                    }
                    if (s.OnFail == PostActionType.GotoStep && section.FindIndex(x => x.Id == s.OnFailTargetStepId) <= section.IndexOf(s))
                        throw new InvalidDataException("失败仅可跳至本段后续步骤");
                    if (section == seq.Cleanup && s.Type == StepType.SyncBarrier) throw new InvalidDataException("清理禁止同步等待");
                    if (section == seq.Cleanup && s.Type == StepType.Notification && (!s.Inputs.TryGetValue("Operation", out var nop) || string.Equals(nop?.ToString(), "Wait", StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidDataException("清理禁止阻塞等待通知");
                    if (section == seq.Cleanup && s.Type == StepType.Queue && (!s.Inputs.TryGetValue("Operation", out var qop) || string.Equals(qop?.ToString(), "Dequeue", StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidDataException("清理禁止阻塞出队");
                }
                FlowGraph.Build(section);
            }
        }
        foreach (var name in names.Keys) if (!visited.Contains(name)) CheckCalls(name);
        return file;
    }
}
