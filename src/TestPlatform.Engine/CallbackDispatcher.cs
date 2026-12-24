using static TestPlatform.CallbackId;

namespace TestPlatform;

// A dispatcher belongs to one socket execution. Callback locals are isolated;
// only FileGlobals are written back to the caller.
internal sealed class CallbackDispatcher(SequenceFile file, string entry,
    Func<SequenceDefinition, Variables, CancellationToken, bool, Task<StepStatus>> execute)
{
    readonly Dictionary<CallbackId, SequenceDefinition> bindings = SequenceCallbacks.Bind(file);
    readonly bool interactive = entry != file.EntryName;
    bool invoking;
    public bool ObserveSteps => !invoking && bindings.Count > 1;

    static readonly CallbackId[] Before =
    [
        SequenceFileLoad, ModelOptions, ModelPluginConfiguration, ModelPluginOptions,
        ReportOptions, DatabaseOptions, ProcessSetup, PreUUTLoop, PreUUT,
        GetReportFilePath, ModifyReportHeader, PreMainSequence
    ];
    static readonly CallbackId[] After =
    [
        PostMainSequence, SequenceFilePostResults, ModifyReportFooter, TestReport,
        LogToDatabase, PostUUT, PostUUTLoop, ProcessCleanup, SequenceFileUnload
    ];
    static readonly CallbackId[] BeforeInteractive = [SequenceFileLoad, SequenceFilePreInteractive];
    static readonly CallbackId[] AfterInteractive = [SequenceFilePostInteractive, SequenceFilePostResults, SequenceFileUnload];

    public static StepStatus Merge(StepStatus a, StepStatus b)
    {
        if (a == StepStatus.Error || b == StepStatus.Error) return StepStatus.Error;
        if (a == StepStatus.Terminated || b == StepStatus.Terminated) return StepStatus.Terminated;
        if (a == StepStatus.Failed || b == StepStatus.Failed) return StepStatus.Failed;
        return a;
    }

    public async Task<StepStatus> RunAsync(SequenceDefinition start, Variables globals, CancellationToken ct)
    {
        if (bindings.Count == 1) return await execute(start, globals, ct, false);
        var status = StepStatus.Passed;
        var mainStarted = false;
        try
        {
            foreach (var id in interactive ? BeforeInteractive : Before)
            {
                status = await Invoke(id, globals, ct, false, status);
                if (status != StepStatus.Passed) break;
            }
            if (status == StepStatus.Passed)
            {
                mainStarted = true;
                status = await execute(start, globals, ct, false);
            }
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            foreach (var id in interactive ? AfterInteractive : After)
            {
                if (!mainStarted && id is PostMainSequence or SequenceFilePostInteractive) continue;
                status = Merge(status, await Invoke(id, globals, cleanup.Token, true, status));
            }
        }
        return status;
    }

    public async Task<StepStatus> Invoke(CallbackId id, Variables caller, CancellationToken ct, bool cleaning,
        StepStatus status, string? sequence = null, string section = "", StepDefinition? step = null, int attempt = 0)
    {
        if (invoking || !bindings.TryGetValue(id, out var target) || target.Name == entry)
            return StepStatus.Passed;
        var local = new Variables();
        foreach (var (key, value) in caller)
            if (key.StartsWith("FileGlobals.") || key.StartsWith("StationGlobals.") || key.StartsWith("RunState.")) local[key] = value;
        local["Parameters.SequenceName"] = sequence ?? entry;
        local["Parameters.Section"] = section;
        local["Parameters.StepId"] = step?.Id ?? "";
        local["Parameters.StepName"] = step?.Name ?? "";
        local["Parameters.Attempt"] = (double)attempt;
        local["Parameters.Status"] = status.ToString();
        if (id == PreUUT)
            local["Parameters.UutSerialNumber"] = caller.TryGetValue("RunState.UutSerialNumber", out var sn) ? sn : "";
        invoking = true;
        try { return await execute(target, local, ct, cleaning); }
        finally
        {
            invoking = false;
            foreach (var (key, value) in local)
                if (key.StartsWith("FileGlobals.") || key.StartsWith("StationGlobals.")) caller[key] = value;
            if (id == PreUUT && local.TryGetValue("Parameters.UutSerialNumber", out var updatedSn)
                && updatedSn is string snStr && !string.IsNullOrWhiteSpace(snStr))
                caller["RunState.UutSerialNumber"] = snStr;
        }
    }

    public async Task<StepStatus> AfterStep(Variables caller, CancellationToken ct, bool cleaning, StepStatus status,
        string sequence, string section, StepDefinition step, int attempt)
    {
        Task<StepStatus> Call(CallbackId id) => Invoke(id, caller, ct, cleaning, status, sequence, section, step, attempt);
        var result = await Call(SequenceFilePostStep);
        if (status is StepStatus.Error or StepStatus.Failed)
            result = Merge(result, await Call(status == StepStatus.Error ? SequenceFilePostStepRuntimeError : SequenceFilePostStepFailure));
        result = Merge(result, await Call(SequenceFilePostResultListEntry));
        if (!interactive) result = Merge(result, await Call(ModifyReportEntry));
        return result;
    }
}
