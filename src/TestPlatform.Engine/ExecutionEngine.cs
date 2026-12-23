using System.Diagnostics;
using System.Text.RegularExpressions;
namespace TestPlatform;

public sealed class ExecutionEngine(IModuleRegistry modules, LockManager locks, IResultSink results,
    RendezvousManager? batch = null, DebugController? debug = null)
{
    readonly Expressions expr = new();
    readonly Stopwatch clock = new();
    public Variables Watch { get; private set; } = new();
    public void Check(SequenceFile file, string? startAt = null)
    {
        if (startAt != null && !file.Sequences.Any(s => s.Name == startAt && s.Main.Any(step => step.Enabled)))
            throw new InvalidDataException("选中的序列不存在或 Main 段没有启用步骤");
        foreach (var seq in file.Sequences)
            foreach (var s in seq.Setup.Concat(seq.Main).Concat(seq.Cleanup))
            {
                if (!s.Enabled) continue;
                if (s.Type is StepType.Action or StepType.NumericLimit or StepType.PassFail or StepType.StringValue or StepType.MultipleNumeric)
                    modules.Resolve(s.ModuleKey ?? "");
                if (s.Type == StepType.SyncBarrier && batch == null) throw new InvalidDataException("需要 Batch 模式");
                expr.Check(s, seq, file, seq.Name == startAt);
            }
    }
    public async Task<StepStatus> RunAsync(SequenceFile file, ExecutionContext ctx, CancellationToken ct, string? startAt = null)
    {
        Check(file, startAt);
        clock.Restart();
        Watch = new();
        Watch.Import("FileGlobals", file.FileGlobals);
        Watch["RunState.SocketIndex"] = (double)ctx.SocketIndex;
        Watch["RunState.UutSerialNumber"] = ctx.UutSerialNumber;
        var entry = startAt ?? file.EntryName;
        CallbackDispatcher callbacks = null!;
        callbacks = new CallbackDispatcher(file, entry, (seq, vars, token, cleaning) =>
            Run(seq, vars, 0, token, cleaning));
        var status = await callbacks.RunAsync(file.Sequences.Single(q => q.Name == entry), Watch, ct);
        await Emit(entry, "Summary", new() { Id = "", Name = file.Name }, 0, status, null, "", clock.Elapsed.TotalMilliseconds);
        return status;

        ValueTask Emit(string seq, string section, StepDefinition s, int attempt, StepStatus status, double? value, string message, double elapsed)
            => results.PublishAsync(new(ctx.ExecutionId, ctx.SocketIndex, ctx.UutSerialNumber, seq, section, s.Id, s.Name, attempt, status.ToString(), value, message, DateTimeOffset.Now, elapsed));

        async Task<StepStatus> Run(SequenceDefinition seq, Variables v, int depth, CancellationToken token, bool cleaning)
        {
            if (depth > 24) throw new InvalidDataException("子序列嵌套过深");
            v.Import("Locals", seq.Locals);
            var overall = StepStatus.Passed;
            try
            {
                await Section(seq.Setup, "Setup", token, false);
                if (overall == StepStatus.Passed) await Section(seq.Main, "Main", token, false);
                if (token.IsCancellationRequested && overall != StepStatus.Error) overall = StepStatus.Terminated;
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await Section(seq.Cleanup, "Cleanup", cleanup.Token, true);
            }
            return overall;

            async Task Section(List<StepDefinition> steps, string section, CancellationToken cancel, bool cleanup)
            {
                for (int i = 0; i < steps.Count; i++)
                {
                    var s = steps[i];
                    StepStatus status;
                    for (int attempt = 1; ; attempt++)
                    {
                        bool observe = callbacks.ObserveSteps && s.Enabled && !cancel.IsCancellationRequested;
                        if (observe)
                        {
                            var before = await callbacks.Invoke(CallbackId.SequenceFilePreStep, v, cancel,
                                cleanup || cleaning, StepStatus.Running, seq.Name, section, s, attempt);
                            overall = CallbackDispatcher.Merge(overall, before);
                            if (before != StepStatus.Passed && !cleanup) return;
                        }
                        var timer = Stopwatch.StartNew();
                        StepOutput? output = null;
                        string message = "";
                        try
                        {
                            cancel.ThrowIfCancellationRequested();
                            if (!cleanup && !cleaning && debug != null && attempt == 1) await debug.BeforeAsync(s.Id, depth, cancel);
                            v["Step.Result.Status"] = "Running"; v["Step.Result.Numeric"] = null;
                            v["Step.Limits.Low"] = s.Limits?.Low; v["Step.Limits.High"] = s.Limits?.High;
                            if (!s.Enabled || s.Precondition != null && !Expressions.Bool(expr.Evaluate(s.Precondition, v)))
                                status = StepStatus.Skipped;
                            else
                            {
                                expr.ExecuteStatements(s.PreExpression, v);
                                var inputs = s.Inputs.ToDictionary(k => k.Key, k => Variables.ConvertValue(k.Value) is string t && t.StartsWith("${") && t.EndsWith('}') ? expr.Evaluate(t[2..^1], v) : Variables.ConvertValue(k.Value));
                                using (var held = string.IsNullOrWhiteSpace(s.LockName) ? null : await locks.AcquireAsync(s.LockName, TimeSpan.FromMilliseconds(s.LockTimeoutMs), cancel))
                                using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel))
                                {
                                    limit.CancelAfter(s.TimeoutMs);
                                    var ctStep = limit.Token;
                                    if (s.Type == StepType.Statement) output = new();
                                    else if (s.Type == StepType.SyncBarrier) { await batch!.WaitAsync(s.Target!, ctStep); output = new(); }
                                    else if (s.Type == StepType.SequenceCall)
                                    {
                                        var child = new Variables();
                                        foreach (var p in v.Where(x => x.Key.StartsWith("FileGlobals.") || x.Key.StartsWith("RunState."))) child[p.Key] = p.Value;
                                        child.Import("Parameters", inputs);
                                        var sub = await Run(file.Sequences.Single(q => q.Name == s.Target), child, depth + 1, ctStep, cleanup || cleaning);
                                        foreach (var p in child.Where(x => x.Key.StartsWith("FileGlobals."))) v[p.Key] = p.Value;
                                        if (sub == StepStatus.Error) throw new InvalidOperationException("子序列错误");
                                        if (sub == StepStatus.Terminated) throw new OperationCanceledException("子序列中止", ctStep);
                                        output = new(sub == StepStatus.Passed, Data: inputs.Keys.ToDictionary(k => k, k => child["Parameters." + k]));
                                    }
                                    else output = await modules.Resolve(s.ModuleKey!).ExecuteAsync(inputs, ctx, ctStep);
                                    ctStep.ThrowIfCancellationRequested();
                                }
                                message = output.Message ?? "";
                                v["Step.Result.Numeric"] = output.NumericValue;
                                foreach (var (key, target) in s.OutputMappings)
                                    v.Set(target, output.Data != null && output.Data.TryGetValue(key, out var data) ? data : key == "Value" ? output.NumericValue : throw new InvalidDataException("无输出 " + key));
                                bool pass = s.StatusExpression != null ? Expressions.Bool(expr.Evaluate(s.StatusExpression, v)) : Judge(s, output, inputs);
                                status = pass ? StepStatus.Passed : StepStatus.Failed;
                                v["Step.Result.Status"] = status.ToString();
                                expr.ExecuteStatements(s.PostExpression, v);
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            status = cancel.IsCancellationRequested && !cleanup ? StepStatus.Terminated : StepStatus.Error;
                            message = status == StepStatus.Terminated ? "取消" : "超时或模块中断";
                        }
                        catch (Exception ex) { status = StepStatus.Error; message = ex.Message; }
                        await Emit(seq.Name, section, s, attempt, status, output?.NumericValue, message, timer.Elapsed.TotalMilliseconds);
                        if (observe && !cancel.IsCancellationRequested)
                        {
                            var after = await callbacks.AfterStep(v, cancel, cleanup || cleaning, status, seq.Name, section, s, attempt);
                            overall = CallbackDispatcher.Merge(overall, after);
                            if (after != StepStatus.Passed && !cleanup)
                            {
                                overall = CallbackDispatcher.Merge(overall, status);
                                return;
                            }
                        }
                        if (status != StepStatus.Failed || attempt > s.RetryCount || s.Type is not (StepType.NumericLimit or StepType.PassFail)) break;
                    }
                    if (status is StepStatus.Skipped or StepStatus.Passed) continue;
                    if (overall != StepStatus.Error && (overall == StepStatus.Passed || status != StepStatus.Failed)) overall = status;
                    if (cleanup) continue;
                    if (status != StepStatus.Failed || s.OnFail == PostActionType.GotoCleanup) return;
                    if (s.OnFail == PostActionType.Terminate) { overall = StepStatus.Terminated; return; }
                    if (s.OnFail == PostActionType.GotoStep) i = steps.FindIndex(t => t.Id == s.OnFailTargetStepId) - 1;
                }
            }
        }
    }
    static bool Judge(StepDefinition s, StepOutput output, Dictionary<string, object?> inputs)
    {
        bool InRange(double d)
        {
            var l = s.Limits!;
            return double.IsFinite(d) && l.Comparison switch
            {
                "GELE" => d >= l.Low && d <= l.High,
                "GTLT" => d > l.Low && d < l.High,
                "EQ" => d == l.Low,
                _ => false
            };
        }
        return s.Type switch
        {
            StepType.NumericLimit => InRange(Expressions.Number(output.NumericValue)),
            StepType.MultipleNumeric => output.Data?["Values"] is double[] { Length: > 0 } a && a.All(InRange),
            StepType.StringValue => output.StringValue is string str && (inputs.TryGetValue("Pattern", out var pattern) ?
                Regex.IsMatch(str, (string)pattern!, RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(200)) : str == (string)inputs["Expected"]!),
            StepType.Action => true,
            _ => output.Passed
        };
    }
}
