namespace TestPlatform;

// Declaration order is the order of the callback picker, not the execution order.
public enum CallbackId
{
    SequenceFilePreStep, SequenceFilePostStep,
    SequenceFilePreInteractive, SequenceFilePostInteractive,
    SequenceFileLoad, SequenceFileUnload,
    SequenceFilePostResultListEntry, SequenceFilePostResults,
    SequenceFilePostStepRuntimeError, SequenceFilePostStepFailure,
    MainSequence, PreMainSequence, PostMainSequence,
    PreUUT, PostUUT, PreUUTLoop, PostUUTLoop,
    ReportOptions, DatabaseOptions, ModelOptions, ModelPluginOptions,
    ModelPluginConfiguration, TestReport, ModifyReportHeader, ModifyReportEntry,
    ModifyReportFooter, LogToDatabase, ProcessSetup, ProcessCleanup, GetReportFilePath
}

public static class SequenceCallbacks
{
    public static readonly IReadOnlyList<CallbackId> All = Array.AsReadOnly(Enum.GetValues<CallbackId>());
    static readonly Dictionary<string, CallbackId> Names = All.ToDictionary(id => id.ToString(), StringComparer.OrdinalIgnoreCase);

    public static string Category(this CallbackId id) =>
        id < CallbackId.MainSequence ? "Engine Callback" : "Model Callback";

    public static CallbackId? Match(string name) => Names.TryGetValue(name, out var id) ? id : null;

    public static Dictionary<CallbackId, SequenceDefinition> Bind(SequenceFile file)
    {
        var result = new Dictionary<CallbackId, SequenceDefinition>();
        foreach (var seq in file.Sequences)
        {
            var id = Match(seq.Name);
            if (seq.Name == file.EntryName)
            {
                if (id != null && id != CallbackId.MainSequence)
                    throw new InvalidDataException($"入口不能占用回调名称 {seq.Name}");
                id = CallbackId.MainSequence;
            }
            if (id.HasValue && !result.TryAdd(id.Value, seq))
                throw new InvalidDataException($"重复的回调序列 {id}");
        }
        return result;
    }
}
