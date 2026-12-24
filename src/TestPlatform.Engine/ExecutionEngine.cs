using System.Diagnostics;
using System.Text.RegularExpressions;
namespace TestPlatform;

public sealed class ExecutionEngine(IModuleRegistry modules, LockManager locks, IResultSink results,
    RendezvousManager? batch = null, DebugController? debug = null, StationGlobalsStore? stationGlobals = null,
    NotificationManager? notifications = null, QueueManager? queues = null,
    Func<string, string, string[], CancellationToken, Task<int>>? popupHandler = null)
{
    readonly Expressions expr = new();
    readonly Stopwatch clock = new();
    readonly NotificationManager notifyMgr = notifications ?? new();
    readonly QueueManager queueMgr = queues ?? new();
    public Variables Watch { get; private set; } = new();
    public void Check(SequenceFile file, string? startAt = null)
    {
        if (startAt != null && !file.Sequences.Any(s => s.Name == startAt && s.Main.Any(step => step.Enabled)))
            throw new InvalidDataException("选中的序列不存在或 Main 段没有启用步骤");
        var sg = stationGlobals?.Snapshot();
        foreach (var seq in file.Sequences)
            foreach (var s in seq.Setup.Concat(seq.Main).Concat(seq.Cleanup))
            {
                if (!s.Enabled || s.RunMode == StepRunMode.Skip) continue;
                if (s.Type is StepType.Action or StepType.NumericLimit or StepType.PassFail or StepType.StringValue or StepType.MultipleNumeric)
                    modules.Resolve(s.ModuleKey ?? "");
                if (s.Type == StepType.SyncBarrier && batch == null) throw new InvalidDataException("需要 Batch 模式");
                expr.Check(s, seq, file, seq.Name == startAt, sg);
            }
    }
    public async Task<StepStatus> RunAsync(SequenceFile file, ExecutionContext ctx, CancellationToken ct, string? startAt = null)
    {
        Check(file, startAt);
        clock.Restart();
        Watch = new();
        Watch.Import("FileGlobals", file.FileGlobals);
        if (stationGlobals != null) Watch.Import("StationGlobals", stationGlobals.Snapshot());
        Watch["RunState.SocketIndex"] = (double)ctx.SocketIndex;
        Watch["RunState.UutSerialNumber"] = ctx.UutSerialNumber;
        var entry = startAt ?? file.EntryName;
        CallbackDispatcher callbacks = null!;
        callbacks = new CallbackDispatcher(file, entry, (seq, vars, token, cleaning) =>
            Run(seq, vars, 0, token, cleaning));
        StepStatus status;
        try
        {
            status = await callbacks.RunAsync(file.Sequences.Single(q => q.Name == entry), Watch, ct);
        }
        finally
        {
            if (stationGlobals != null)
            {
                var updates = Watch.Where(x => x.Key.StartsWith("StationGlobals."))
                    .ToDictionary(x => x.Key[15..], x => x.Value);
                stationGlobals.ApplyUpdates(updates);
            }
        }
        await Emit(entry, "Summary", new() { Id = "", Name = file.Name }, 0, status, null, "", clock.Elapsed.TotalMilliseconds, showInRunPanel: false);
        return status;

        string CurrentSerial() => Watch.TryGetValue("RunState.UutSerialNumber", out var cur) && cur is string s && !string.IsNullOrWhiteSpace(s) ? s : ctx.UutSerialNumber;

        ValueTask Emit(string seq, string section, StepDefinition s, int attempt, StepStatus status, double? value, string message, double elapsed,
            string spec = "", string unit = "", bool showInRunPanel = true, bool isGroupHeader = false)
            => results.PublishAsync(new(ctx.ExecutionId, ctx.SocketIndex, CurrentSerial(), seq, section, s.Id, s.Name, attempt,
                isGroupHeader ? "Done" : status.ToString(), value, message, DateTimeOffset.Now, elapsed, spec, unit, showInRunPanel, isGroupHeader));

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
                var flow = FlowGraph.Build(steps);
                var loops = new Stack<LoopState>();
                HashSet<int> takenIfs = [];
                Dictionary<int, int> activeCases = [];
                int gotoCount = 0;

                void ExitScopesForTarget(int targetIdx)
                {
                    while (loops.Count > 0)
                    {
                        var top = loops.Peek();
                        if (targetIdx >= top.Start && targetIdx <= flow.BlockEnd[top.Start]) break;
                        loops.Pop();
                    }
                    takenIfs.RemoveWhere(ifStart => targetIdx < ifStart || targetIdx > flow.BlockEnd[ifStart]);
                    foreach (var selStart in activeCases.Keys.Where(sel => targetIdx < sel || targetIdx > flow.BlockEnd[sel]).ToList())
                        activeCases.Remove(selStart);
                }

                (StepOutput Output, int? JumpTo) ExecuteFlow(int index, StepDefinition step)
                {
                    var f = step.Flow!;
                    int maxIter = f.MaxIterations ?? FlowGraph.DefaultMaxIterations;
                    switch (f.Kind)
                    {
                        case FlowKind.If:
                        {
                            takenIfs.Remove(index);
                            bool cond = Expressions.Bool(expr.Evaluate(f.Condition!, v));
                            if (cond) { takenIfs.Add(index); return (new(true, Message: "True"), null); }
                            return (new(true, Message: "False"), flow.NextBranch[index]);
                        }
                        case FlowKind.ElseIf:
                        {
                            int ifStart = flow.BlockStart[index];
                            if (takenIfs.Contains(ifStart))
                                return (new(true, Message: "Skipped"), flow.BlockEnd[ifStart]);
                            bool cond = Expressions.Bool(expr.Evaluate(f.Condition!, v));
                            if (cond) { takenIfs.Add(ifStart); return (new(true, Message: "True"), null); }
                            return (new(true, Message: "False"), flow.NextBranch[index]);
                        }
                        case FlowKind.Else:
                        {
                            int ifStart = flow.BlockStart[index];
                            if (takenIfs.Contains(ifStart))
                                return (new(true, Message: "Skipped"), flow.BlockEnd[ifStart]);
                            takenIfs.Add(ifStart);
                            return (new(true, Message: "Else"), null);
                        }
                        case FlowKind.Select:
                        {
                            var val = expr.Evaluate(f.Condition!, v);
                            foreach (var caseIdx in flow.Cases[index])
                            {
                                var caseVal = expr.Evaluate(steps[caseIdx].Flow!.Condition!, v);
                                if (Equals(val, caseVal))
                                {
                                    activeCases[index] = caseIdx;
                                    return (new(true, Message: $"Match -> {steps[caseIdx].Name}"), caseIdx);
                                }
                            }
                            if (flow.DefaultCase.TryGetValue(index, out var defIdx))
                            {
                                activeCases[index] = defIdx;
                                return (new(true, Message: "Default"), defIdx);
                            }
                            return (new(true, Message: "NoMatch"), flow.BlockEnd[index]);
                        }
                        case FlowKind.Case:
                        {
                            int selStart = flow.BlockStart[index];
                            if (activeCases.TryGetValue(selStart, out var active) && active == index)
                            {
                                activeCases.Remove(selStart);
                                return (new(true, Message: f.IsDefault == true ? "Default" : "Matched"), null);
                            }
                            return (new(true, Message: "EndCase"), flow.BlockEnd[selStart]);
                        }
                        case FlowKind.For:
                        {
                            expr.ExecuteStatements(f.InitExpression, v);
                            bool cond = Expressions.Bool(expr.Evaluate(f.Condition!, v));
                            if (!cond) return (new(true, Message: "False"), flow.BlockEnd[index] + 1);
                            loops.Push(new LoopState(index, FlowKind.For, maxIter));
                            return (new(true, Message: "Iter 1"), null);
                        }
                        case FlowKind.While:
                        {
                            bool cond = Expressions.Bool(expr.Evaluate(f.Condition!, v));
                            if (!cond) return (new(true, Message: "False"), flow.BlockEnd[index] + 1);
                            loops.Push(new LoopState(index, FlowKind.While, maxIter));
                            return (new(true, Message: "Iter 1"), null);
                        }
                        case FlowKind.DoWhile:
                        {
                            loops.Push(new LoopState(index, FlowKind.DoWhile, maxIter));
                            return (new(true, Message: "Iter 1"), null);
                        }
                        case FlowKind.ForEach:
                        {
                            var raw = expr.Evaluate(f.CollectionExpression!, v);
                            if (raw is not object?[] arr) throw new InvalidDataException("ForEach 集合表达式必须返回数组");
                            if (arr.Length == 0) return (new(true, Message: "Empty"), flow.BlockEnd[index] + 1);
                            var snapshot = (object?[])arr.Clone();
                            v.Set(f.ItemVariable!, snapshot[0]);
                            if (!string.IsNullOrWhiteSpace(f.IndexVariable)) v.Set(f.IndexVariable, 0d);
                            loops.Push(new LoopState(index, FlowKind.ForEach, maxIter) { Items = snapshot, Index = 0 });
                            return (new(true, Message: $"Item 1/{snapshot.Length}"), null);
                        }
                        case FlowKind.SweepLoop:
                        {
                            double startVal = Expressions.Number(expr.Evaluate(f.StartExpression!, v));
                            double stopVal = Expressions.Number(expr.Evaluate(f.StopExpression!, v));
                            double stepVal = Expressions.Number(expr.Evaluate(f.StepExpression!, v));
                            if (stepVal == 0) throw new InvalidDataException("SweepLoop 步长不能为 0");
                            double eps = Math.Abs(stepVal) * 1e-9;
                            bool inRange = stepVal > 0 ? startVal <= stopVal + eps : startVal >= stopVal - eps;
                            if (!inRange) return (new(true, Message: "OutOfRange"), flow.BlockEnd[index] + 1);
                            v.Set(f.Variable!, startVal);
                            loops.Push(new LoopState(index, FlowKind.SweepLoop, maxIter)
                            {
                                StartVal = startVal, StopVal = stopVal, StepVal = stepVal, Eps = eps, Index = 0
                            });
                            return (new(true, Message: $"Sweep={startVal}"), null);
                        }
                        case FlowKind.Break:
                        {
                            int target = flow.BreakTarget[index];
                            if (steps[target].Flow!.Kind != FlowKind.Select)
                            {
                                while (loops.Count > 0)
                                {
                                    var popped = loops.Pop();
                                    if (popped.Start == target) break;
                                }
                            }
                            else activeCases.Remove(target);
                            return (new(true, Message: "Break"), flow.BlockEnd[target] + 1);
                        }
                        case FlowKind.Continue:
                        {
                            int target = flow.ContinueTarget[index];
                            return (new(true, Message: "Continue"), flow.BlockEnd[target]);
                        }
                        case FlowKind.Goto:
                        {
                            if (++gotoCount > maxIter) throw new InvalidDataException($"Goto 跳转次数超过上限 ({maxIter})");
                            int targetIdx = flow.GotoTarget[index];
                            ExitScopesForTarget(targetIdx);
                            return (new(true, Message: $"Goto -> {steps[targetIdx].Name}"), targetIdx);
                        }
                        case FlowKind.End:
                        {
                            int start = flow.BlockStart[index];
                            var startKind = steps[start].Flow!.Kind;
                            if (startKind == FlowKind.If) { takenIfs.Remove(start); return (new(true), null); }
                            if (startKind == FlowKind.Select) { activeCases.Remove(start); return (new(true), null); }
                            if (loops.Count == 0 || loops.Peek().Start != start) return (new(true), null);
                            var frame = loops.Peek();
                            var lf = steps[start].Flow!;
                            switch (frame.Kind)
                            {
                                case FlowKind.For:
                                    expr.ExecuteStatements(lf.IncrementExpression, v);
                                    if (Expressions.Bool(expr.Evaluate(lf.Condition!, v)))
                                    {
                                        if (frame.Iterations >= frame.MaxIterations)
                                            throw new InvalidDataException($"For 循环次数超过上限 ({frame.MaxIterations})");
                                        frame.Iterations++;
                                        return (new(true, Message: $"Iter {frame.Iterations}"), start + 1);
                                    }
                                    loops.Pop();
                                    return (new(true, Message: "Done"), null);
                                case FlowKind.While:
                                case FlowKind.DoWhile:
                                    if (Expressions.Bool(expr.Evaluate(lf.Condition!, v)))
                                    {
                                        if (frame.Iterations >= frame.MaxIterations)
                                            throw new InvalidDataException($"{frame.Kind} 循环次数超过上限 ({frame.MaxIterations})");
                                        frame.Iterations++;
                                        return (new(true, Message: $"Iter {frame.Iterations}"), start + 1);
                                    }
                                    loops.Pop();
                                    return (new(true, Message: "Done"), null);
                                case FlowKind.ForEach:
                                {
                                    int nextIdx = frame.Index + 1;
                                    if (nextIdx < frame.Items!.Length)
                                    {
                                        if (frame.Iterations >= frame.MaxIterations)
                                            throw new InvalidDataException($"ForEach 循环次数超过上限 ({frame.MaxIterations})");
                                        frame.Index = nextIdx;
                                        frame.Iterations++;
                                        v.Set(lf.ItemVariable!, frame.Items[nextIdx]);
                                        if (!string.IsNullOrWhiteSpace(lf.IndexVariable)) v.Set(lf.IndexVariable, (double)nextIdx);
                                        return (new(true, Message: $"Item {nextIdx + 1}/{frame.Items.Length}"), start + 1);
                                    }
                                    loops.Pop();
                                    return (new(true, Message: "Done"), null);
                                }
                                case FlowKind.SweepLoop:
                                {
                                    int nextIter = frame.Index + 1;
                                    double nextVal = frame.StartVal + nextIter * frame.StepVal;
                                    bool inRange = frame.StepVal > 0 ? nextVal <= frame.StopVal + frame.Eps : nextVal >= frame.StopVal - frame.Eps;
                                    if (inRange)
                                    {
                                        if (frame.Iterations >= frame.MaxIterations)
                                            throw new InvalidDataException($"SweepLoop 循环次数超过上限 ({frame.MaxIterations})");
                                        frame.Index = nextIter;
                                        frame.Iterations++;
                                        v.Set(lf.Variable!, nextVal);
                                        return (new(true, Message: $"Sweep={nextVal}"), start + 1);
                                    }
                                    loops.Pop();
                                    return (new(true, Message: "Done"), null);
                                }
                                default:
                                    return (new(true), null);
                            }
                        }
                        default:
                            throw new InvalidDataException("未知流程类型 " + f.Kind);
                    }
                }

                for (int i = 0; i < steps.Count; i++)
                {
                    var s = steps[i];
                    StepStatus status;
                    int? jumpTo = null;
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
                        Dictionary<string, object?>? resolvedInputs = null;
                        jumpTo = null;
                        try
                        {
                            cancel.ThrowIfCancellationRequested();
                            if (!cleanup && !cleaning && debug != null && attempt == 1)
                                await debug.BeforeAsync(seq.Name, section, s.Id, s.Name, depth, new Dictionary<string, object?>(v), cancel);
                            v["Step.Result.Status"] = "Running"; v["Step.Result.Numeric"] = null;
                            v["Step.Limits.Low"] = s.Limits?.Low; v["Step.Limits.High"] = s.Limits?.High;
                            if (!s.Enabled || s.RunMode == StepRunMode.Skip || s.Precondition != null && !Expressions.Bool(expr.Evaluate(s.Precondition, v)))
                            {
                                status = StepStatus.Skipped;
                                if (s.Type == StepType.FlowControl && FlowGraph.IsBlockOpener(s.Flow!.Kind))
                                    jumpTo = flow.BlockEnd[i] + 1;
                            }
                            else if (s.RunMode == StepRunMode.ForcePass && s.Type != StepType.FlowControl)
                            {
                                status = StepStatus.Passed;
                                message = "ForcePass";
                                v["Step.Result.Status"] = "Passed";
                            }
                            else if (s.RunMode == StepRunMode.ForceFail && s.Type != StepType.FlowControl)
                            {
                                status = StepStatus.Failed;
                                message = "ForceFail";
                                v["Step.Result.Status"] = "Failed";
                            }
                            else
                            {
                                expr.ExecuteStatements(s.PreExpression, v);
                                var inputs = s.Inputs.ToDictionary(k => k.Key, k => Variables.ConvertValue(k.Value) is string t && t.StartsWith("${") && t.EndsWith('}') ? expr.Evaluate(t[2..^1], v) : Variables.ConvertValue(k.Value));
                                resolvedInputs = inputs;
                                using (var held = string.IsNullOrWhiteSpace(s.LockName) ? null : await locks.AcquireAsync(s.LockName, TimeSpan.FromMilliseconds(s.LockTimeoutMs), cancel))
                                using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel))
                                {
                                    limit.CancelAfter(s.TimeoutMs);
                                    var ctStep = limit.Token;
                                    if (s.Type == StepType.Statement || s.Type == StepType.Label) output = new();
                                    else if (s.Type == StepType.FlowControl) (output, jumpTo) = ExecuteFlow(i, s);
                                    else if (s.Type == StepType.Wait)
                                    {
                                        double ms = inputs.TryGetValue("DurationMs", out var rawMs) ? Expressions.Number(rawMs) : 0d;
                                        if (ms is < 0 or > 3_600_000) throw new InvalidDataException("Wait 时间超出范围 (0..3600000 ms)");
                                        if (ms > 0) await Task.Delay(TimeSpan.FromMilliseconds(ms), ctStep);
                                        output = new(true, Message: $"Wait {ms:0}ms");
                                    }
                                    else if (s.Type == StepType.MessagePopup)
                                    {
                                        var title = inputs.TryGetValue("Title", out var t) ? t?.ToString() ?? s.Name : s.Name;
                                        var msg = inputs.TryGetValue("Message", out var m) ? m?.ToString() ?? "" : "";
                                        var buttons = inputs.TryGetValue("Buttons", out var b) && b is object?[] arr && arr.Length > 0
                                            ? arr.Select(x => x?.ToString() ?? "OK").ToArray()
                                            : ["OK"];
                                        int defaultBtn = inputs.TryGetValue("DefaultButton", out var db) ? (int)Expressions.Number(db) : 1;
                                        int hit = popupHandler != null ? await popupHandler(title, msg, buttons, ctStep) : defaultBtn;
                                        output = new(true, NumericValue: hit, Message: $"Button {hit}",
                                            Data: new Dictionary<string, object?> { ["ButtonHit"] = (double)hit });
                                    }
                                    else if (s.Type == StepType.Notification)
                                    {
                                        var op = inputs.TryGetValue("Operation", out var o) ? o?.ToString() ?? "Wait" : "Wait";
                                        if (string.Equals(op, "Set", StringComparison.OrdinalIgnoreCase)) notifyMgr.Set(s.Target!);
                                        else if (string.Equals(op, "Clear", StringComparison.OrdinalIgnoreCase)) notifyMgr.Clear(s.Target!);
                                        else if (string.Equals(op, "Wait", StringComparison.OrdinalIgnoreCase)) await notifyMgr.WaitAsync(s.Target!, ctStep);
                                        else throw new InvalidDataException("无效的 Notification 操作 " + op);
                                        output = new(true, Message: $"{op} {s.Target}");
                                    }
                                    else if (s.Type == StepType.Queue)
                                    {
                                        var op = inputs.TryGetValue("Operation", out var o) ? o?.ToString() ?? "Dequeue" : "Dequeue";
                                        if (string.Equals(op, "Enqueue", StringComparison.OrdinalIgnoreCase))
                                        {
                                            queueMgr.Enqueue(s.Target!, inputs.TryGetValue("Value", out var val) ? val : null);
                                            output = new(true, Message: $"Enqueue {s.Target}");
                                        }
                                        else if (string.Equals(op, "Dequeue", StringComparison.OrdinalIgnoreCase))
                                        {
                                            var item = await queueMgr.DequeueAsync(s.Target!, ctStep);
                                            output = new(true, Message: $"Dequeue {s.Target}", Data: new Dictionary<string, object?> { ["Value"] = item });
                                        }
                                        else if (string.Equals(op, "Flush", StringComparison.OrdinalIgnoreCase))
                                        {
                                            queueMgr.Flush(s.Target!);
                                            output = new(true, Message: $"Flush {s.Target}");
                                        }
                                        else throw new InvalidDataException("无效的 Queue 操作 " + op);
                                    }
                                    else if (s.Type == StepType.SyncBarrier) { await batch!.WaitAsync(s.Target!, ctStep); output = new(); }
                                    else if (s.Type == StepType.SequenceCall)
                                    {
                                        if (s.EffectiveShowInRunPanel())
                                            await Emit(seq.Name, section, new StepDefinition { Id = s.Id, Name = $"----------{s.Name}", Type = StepType.SequenceCall },
                                                attempt, StepStatus.Passed, null, "", 0, showInRunPanel: true, isGroupHeader: true);
                                        var child = new Variables();
                                        foreach (var p in v.Where(x => x.Key.StartsWith("FileGlobals.") || x.Key.StartsWith("StationGlobals.") || x.Key.StartsWith("RunState."))) child[p.Key] = p.Value;
                                        child.Import("Parameters", inputs);
                                        var sub = await Run(file.Sequences.Single(q => q.Name == s.Target), child, depth + 1, ctStep, cleanup || cleaning);
                                        foreach (var p in child.Where(x => x.Key.StartsWith("FileGlobals.") || x.Key.StartsWith("StationGlobals."))) v[p.Key] = p.Value;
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
                        bool showRow = s.Type == StepType.SequenceCall ? false : s.EffectiveShowInRunPanel();
                        await Emit(seq.Name, section, s, attempt, status, output?.NumericValue, message, timer.Elapsed.TotalMilliseconds,
                            FormatSpec(s, resolvedInputs), FormatUnit(s), showRow);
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
                    if (status is StepStatus.Skipped or StepStatus.Passed)
                    {
                        if (jumpTo.HasValue) i = jumpTo.Value - 1;
                        continue;
                    }
                    if (overall != StepStatus.Error && (overall == StepStatus.Passed || status != StepStatus.Failed)) overall = status;
                    if (cleanup) continue;
                    if (status != StepStatus.Failed || s.OnFail == PostActionType.GotoCleanup) return;
                    if (s.OnFail == PostActionType.Terminate) { overall = StepStatus.Terminated; return; }
                    if (s.OnFail == PostActionType.GotoStep)
                    {
                        int targetIdx = steps.FindIndex(t => t.Id == s.OnFailTargetStepId);
                        ExitScopesForTarget(targetIdx);
                        i = targetIdx - 1;
                    }
                }
            }
        }
    }
    sealed class LoopState(int start, FlowKind kind, int maxIterations)
    {
        public int Start { get; } = start;
        public FlowKind Kind { get; } = kind;
        public int MaxIterations { get; } = maxIterations;
        public int Iterations { get; set; } = 1;
        public int Index { get; set; }
        public object?[]? Items { get; set; }
        public double StartVal { get; set; }
        public double StopVal { get; set; }
        public double StepVal { get; set; }
        public double Eps { get; set; }
    }
    static string FormatSpec(StepDefinition s, Dictionary<string, object?>? inputs)
    {
        if (s.Type is StepType.NumericLimit or StepType.MultipleNumeric && s.Limits is { } l)
            return l.Comparison == "EQ"
                ? $"{l.Low?.ToString(System.Globalization.CultureInfo.InvariantCulture)}"
                : $"{l.Low?.ToString(System.Globalization.CultureInfo.InvariantCulture)}~{l.High?.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
        if (s.Type == StepType.StringValue && inputs != null)
        {
            if (inputs.TryGetValue("Expected", out var exp) && exp != null) return exp.ToString() ?? "";
            if (inputs.TryGetValue("Pattern", out var pat) && pat != null) return pat.ToString() ?? "";
        }
        return "";
    }

    static string FormatUnit(StepDefinition s) => s.Limits?.Units ?? "";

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
