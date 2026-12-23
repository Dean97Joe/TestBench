using System.Text.Json;
using Xunit;
namespace TestPlatform;

public sealed class FlowControlTests : IModuleRegistry, IStepModule, IResultSink
{
    readonly List<TestEvent> events = [];
    readonly ExecutionContext ctx = new(0, "SN_FLOW", Guid.NewGuid(), new InstrumentPool());
    public string ModuleKey => "test";
    public string DisplayName => "test";
    public IStepModule Resolve(string key) => this;
    public ValueTask PublishAsync(TestEvent item) { events.Add(item); return ValueTask.CompletedTask; }
    public Task<StepOutput> ExecuteAsync(IReadOnlyDictionary<string, object?> inputs, ExecutionContext context, CancellationToken ct)
        => Task.FromResult(new StepOutput(true, NumericValue: 5.0));

    ExecutionEngine Engine() => new(this, new(), this);

    static StepDefinition Flow(string id, FlowKind kind, Action<FlowSpec>? configure = null, string? target = null, bool enabled = true, string? precondition = null)
    {
        var spec = new FlowSpec { Kind = kind };
        configure?.Invoke(spec);
        return new StepDefinition
        {
            Id = id,
            Name = $"{kind}_{id}",
            Type = StepType.FlowControl,
            Flow = spec,
            Target = target,
            Enabled = enabled,
            Precondition = precondition
        };
    }

    static StepDefinition Stmt(string id, string postExpr) => new()
    {
        Id = id,
        Name = $"Stmt_{id}",
        Type = StepType.Statement,
        PostExpression = postExpr
    };

    static SequenceFile MakeFile(List<StepDefinition> main, Dictionary<string, object?>? locals = null, List<StepDefinition>? cleanup = null)
    {
        var file = new SequenceFile
        {
            Name = "FlowTest",
            Sequences =
            [
                new SequenceDefinition
                {
                    Name = "MainSequence",
                    Locals = locals ?? new Dictionary<string, object?>(),
                    Main = main,
                    Cleanup = cleanup ?? [Stmt("cleanup_1", "Locals.Cleaned = true")]
                }
            ]
        };
        file.Sequences[0].Locals.TryAdd("Cleaned", false);
        return file;
    }

    static SequenceFile RoundTrip(SequenceFile file) =>
        SequenceJson.Parse(JsonSerializer.Serialize(file, SequenceJson.Options));

    [Fact]
    public async Task IfElseIfElseAndNesting()
    {
        foreach (var (x, expected) in new[] { (1d, "A"), (2d, "B1"), (3d, "B2"), (9d, "C") })
        {
            var file = RoundTrip(MakeFile(
            [
                Flow("if1", FlowKind.If, f => f.Condition = "Locals.x == 1"),
                Stmt("s1", "Locals.out = \"A\""),
                Flow("ei1", FlowKind.ElseIf, f => f.Condition = "Locals.x <= 3"),
                Flow("if2", FlowKind.If, f => f.Condition = "Locals.x == 2"),
                Stmt("s2", "Locals.out = \"B1\""),
                Flow("el2", FlowKind.Else),
                Stmt("s3", "Locals.out = \"B2\""),
                Flow("e2", FlowKind.End),
                Flow("el1", FlowKind.Else),
                Stmt("s4", "Locals.out = \"C\""),
                Flow("e1", FlowKind.End)
            ], new() { ["x"] = x, ["out"] = "" }));
            var engine = Engine();
            Assert.Equal(StepStatus.Passed, await engine.RunAsync(file, ctx, default));
            Assert.Equal(expected, engine.Watch["Locals.out"]);
        }
    }

    [Fact]
    public async Task DisabledAndFalsePreconditionBlockSkip()
    {
        var file = RoundTrip(MakeFile(
        [
            Flow("if1", FlowKind.If, f => f.Condition = "true", enabled: false),
            Stmt("s1", "Locals.hit += 1"),
            Flow("e1", FlowKind.End),
            Flow("if2", FlowKind.If, f => f.Condition = "true", precondition: "false"),
            Stmt("s2", "Locals.hit += 10"),
            Flow("e2", FlowKind.End),
            Stmt("s3", "Locals.hit += 100")
        ], new() { ["hit"] = 0d }));
        var engine = Engine();
        Assert.Equal(StepStatus.Passed, await engine.RunAsync(file, ctx, default));
        Assert.Equal(100d, engine.Watch["Locals.hit"]);
    }

    [Fact]
    public async Task SelectCaseMatchDefaultNoMatchAndBreak()
    {
        async Task<string> RunSelect(string input, bool withDefault)
        {
            List<StepDefinition> steps =
            [
                Flow("sel", FlowKind.Select, f => f.Condition = "Locals.key"),
                Flow("c1", FlowKind.Case, f => f.Condition = "\"A\""),
                Stmt("s1", "Locals.res = \"hitA\""),
                Flow("brk", FlowKind.Break),
                Stmt("s1b", "Locals.res = \"afterBreak\""),
                Flow("c2", FlowKind.Case, f => f.Condition = "\"B\""),
                Stmt("s2", "Locals.res = \"hitB\""),
            ];
            if (withDefault)
            {
                steps.Add(Flow("cd", FlowKind.Case, f => f.IsDefault = true));
                steps.Add(Stmt("sd", "Locals.res = \"default\""));
            }
            steps.Add(Flow("end", FlowKind.End));
            var file = RoundTrip(MakeFile(steps, new() { ["key"] = input, ["res"] = "none" }));
            var engine = Engine();
            Assert.Equal(StepStatus.Passed, await engine.RunAsync(file, ctx, default));
            return (string)engine.Watch["Locals.res"]!;
        }

        Assert.Equal("hitA", await RunSelect("A", true));
        Assert.Equal("hitB", await RunSelect("B", true));
        Assert.Equal("default", await RunSelect("Z", true));
        Assert.Equal("none", await RunSelect("Z", false));
    }

    [Fact]
    public async Task LoopsForWhileDoWhile()
    {
        var file = RoundTrip(MakeFile(
        [
            Flow("for1", FlowKind.For, f => { f.InitExpression = "Locals.i = 0"; f.Condition = "Locals.i < 4"; f.IncrementExpression = "Locals.i += 1"; }),
            Stmt("fs", "Locals.forSum += Locals.i"),
            Flow("fe", FlowKind.End),

            Flow("w1", FlowKind.While, f => f.Condition = "Locals.w < 3"),
            Stmt("ws", "Locals.w += 1"),
            Flow("we", FlowKind.End),

            Flow("dw1", FlowKind.DoWhile, f => f.Condition = "false"),
            Stmt("dws", "Locals.dw += 1"),
            Flow("dwe", FlowKind.End)
        ], new() { ["i"] = 0d, ["forSum"] = 0d, ["w"] = 0d, ["dw"] = 0d }));
        var engine = Engine();
        Assert.Equal(StepStatus.Passed, await engine.RunAsync(file, ctx, default));
        Assert.Equal(6d, engine.Watch["Locals.forSum"]);
        Assert.Equal(3d, engine.Watch["Locals.w"]);
        Assert.Equal(1d, engine.Watch["Locals.dw"]);
    }

    [Fact]
    public async Task ForEachArrayEmptyAndTypeError()
    {
        var file = RoundTrip(MakeFile(
        [
            Stmt("len", "Locals.count = Len(Locals.arr)"),
            Flow("fe1", FlowKind.ForEach, f => { f.CollectionExpression = "Locals.arr"; f.ItemVariable = "Locals.item"; f.IndexVariable = "Locals.idx"; }),
            Stmt("s1", "Locals.sum += Locals.item + Locals.idx"),
            Flow("e1", FlowKind.End),
            Flow("fe2", FlowKind.ForEach, f => { f.CollectionExpression = "Locals.empty"; f.ItemVariable = "Locals.item"; }),
            Stmt("s2", "Locals.sum += 999"),
            Flow("e2", FlowKind.End)
        ], new() { ["arr"] = new object[] { 10d, 20d, 30d }, ["empty"] = Array.Empty<object>(), ["item"] = 0d, ["idx"] = 0d, ["sum"] = 0d, ["count"] = 0d }));
        var engine = Engine();
        Assert.Equal(StepStatus.Passed, await engine.RunAsync(file, ctx, default));
        Assert.Equal(3d, engine.Watch["Locals.count"]);
        Assert.Equal(63d, engine.Watch["Locals.sum"]);

        var bad = RoundTrip(MakeFile(
        [
            Flow("fe", FlowKind.ForEach, f => { f.CollectionExpression = "Locals.notArr"; f.ItemVariable = "Locals.item"; }),
            Flow("e", FlowKind.End)
        ], new() { ["notArr"] = 123d, ["item"] = 0d }));
        var badEngine = Engine();
        Assert.Equal(StepStatus.Error, await badEngine.RunAsync(bad, ctx, default));
        Assert.Equal(true, badEngine.Watch["Locals.Cleaned"]);
    }

    [Fact]
    public async Task SweepLoopAscendingDescendingZeroStepAndOutOfRange()
    {
        var file = RoundTrip(MakeFile(
        [
            Flow("sw1", FlowKind.SweepLoop, f => { f.Variable = "Locals.v"; f.StartExpression = "0.1"; f.StopExpression = "0.3"; f.StepExpression = "0.1"; }),
            Stmt("s1", "Locals.up += 1"),
            Flow("e1", FlowKind.End),
            Flow("sw2", FlowKind.SweepLoop, f => { f.Variable = "Locals.v"; f.StartExpression = "5.0"; f.StopExpression = "3.0"; f.StepExpression = "-1.0"; }),
            Stmt("s2", "Locals.down += Locals.v"),
            Flow("e2", FlowKind.End),
            Flow("sw3", FlowKind.SweepLoop, f => { f.Variable = "Locals.v"; f.StartExpression = "5.0"; f.StopExpression = "3.0"; f.StepExpression = "1.0"; }),
            Stmt("s3", "Locals.skip += 1"),
            Flow("e3", FlowKind.End)
        ], new() { ["v"] = 0d, ["up"] = 0d, ["down"] = 0d, ["skip"] = 0d }));
        var engine = Engine();
        Assert.Equal(StepStatus.Passed, await engine.RunAsync(file, ctx, default));
        Assert.Equal(3d, engine.Watch["Locals.up"]);
        Assert.Equal(12d, engine.Watch["Locals.down"]);
        Assert.Equal(0d, engine.Watch["Locals.skip"]);

        var zero = RoundTrip(MakeFile(
        [
            Flow("sw", FlowKind.SweepLoop, f => { f.Variable = "Locals.v"; f.StartExpression = "0"; f.StopExpression = "1"; f.StepExpression = "0"; }),
            Flow("e", FlowKind.End)
        ], new() { ["v"] = 0d }));
        Assert.Equal(StepStatus.Error, await Engine().RunAsync(zero, ctx, default));
    }

    [Fact]
    public async Task NestedBreakContinueAndGotoWithLabel()
    {
        var file = RoundTrip(MakeFile(
        [
            Flow("outer", FlowKind.For, f => { f.InitExpression = "Locals.i = 0"; f.Condition = "Locals.i < 3"; f.IncrementExpression = "Locals.i += 1"; }),
            Flow("inner", FlowKind.For, f => { f.InitExpression = "Locals.j = 0"; f.Condition = "Locals.j < 4"; f.IncrementExpression = "Locals.j += 1"; }),
            Flow("if_c", FlowKind.If, f => f.Condition = "Locals.j == 1"),
            Flow("cont", FlowKind.Continue),
            Flow("end_c", FlowKind.End),
            Flow("if_b", FlowKind.If, f => f.Condition = "Locals.j == 3"),
            Flow("brk", FlowKind.Break),
            Flow("end_b", FlowKind.End),
            Stmt("acc", "Locals.hits += 1"),
            Flow("end_in", FlowKind.End),
            Flow("end_out", FlowKind.End),

            Flow("goto1", FlowKind.Goto, target: "lbl"),
            Stmt("never", "Locals.hits += 100"),
            new StepDefinition { Id = "lbl", Name = "TargetLabel", Type = StepType.Label },
            Stmt("after", "Locals.hits += 10")
        ], new() { ["i"] = 0d, ["j"] = 0d, ["hits"] = 0d }));
        var engine = Engine();
        Assert.Equal(StepStatus.Passed, await engine.RunAsync(file, ctx, default));
        // Each outer iteration executes inner j=0 and j=2 (skips j=1, breaks at j=3) -> 3 * 2 = 6, plus 10 = 16
        Assert.Equal(16d, engine.Watch["Locals.hits"]);
    }

    [Fact]
    public async Task MaxIterationsGuardAndCleanup()
    {
        var loopFile = RoundTrip(MakeFile(
        [
            Flow("w", FlowKind.While, f => { f.Condition = "true"; f.MaxIterations = 5; }),
            Stmt("s", "Locals.n += 1"),
            Flow("e", FlowKind.End)
        ], new() { ["n"] = 0d }));
        var engine = Engine();
        Assert.Equal(StepStatus.Error, await engine.RunAsync(loopFile, ctx, default));
        Assert.Equal(5d, engine.Watch["Locals.n"]);
        Assert.Equal(true, engine.Watch["Locals.Cleaned"]);

        var gotoFile = RoundTrip(MakeFile(
        [
            new StepDefinition { Id = "lbl", Name = "Top", Type = StepType.Label },
            Flow("g", FlowKind.Goto, f => f.MaxIterations = 4, target: "lbl")
        ]));
        var gEngine = Engine();
        Assert.Equal(StepStatus.Error, await gEngine.RunAsync(gotoFile, ctx, default));
        Assert.Equal(true, gEngine.Watch["Locals.Cleaned"]);
    }

    [Fact]
    public async Task CancelInsideLoopRunsCleanup()
    {
        using var cts = new CancellationTokenSource();
        var debug = new DebugController();
        debug.Breakpoints.Add("body");
        var file = RoundTrip(MakeFile(
        [
            Flow("w", FlowKind.While, f => f.Condition = "true"),
            Stmt("body", "Locals.n += 1"),
            Flow("e", FlowKind.End)
        ], new() { ["n"] = 0d }));
        var engine = new ExecutionEngine(this, new(), this, null, debug);
        var run = engine.RunAsync(file, ctx, cts.Token);
        Assert.False(run.IsCompleted);
        cts.Cancel();
        Assert.Equal(StepStatus.Terminated, await run);
        Assert.Equal(true, engine.Watch["Locals.Cleaned"]);
    }

    [Fact]
    public async Task ParallelStationsSameSnIsolated()
    {
        var file = RoundTrip(MakeFile(
        [
            Flow("for1", FlowKind.For, f => { f.InitExpression = "Locals.i = 0"; f.Condition = "Locals.i < 5"; f.IncrementExpression = "Locals.i += 1"; }),
            Stmt("s", "Locals.sum += RunState.SocketIndex + 1"),
            Flow("e1", FlowKind.End)
        ], new() { ["i"] = 0d, ["sum"] = 0d }));
        var e0 = Engine();
        var e1 = Engine();
        var t0 = e0.RunAsync(file, new(0, "SAME_SN", Guid.NewGuid(), new InstrumentPool()), default);
        var t1 = e1.RunAsync(file, new(1, "SAME_SN", Guid.NewGuid(), new InstrumentPool()), default);
        var statuses = await Task.WhenAll(t0, t1);
        Assert.All(statuses, s => Assert.Equal(StepStatus.Passed, s));
        Assert.Equal(5d, e0.Watch["Locals.sum"]);
        Assert.Equal(10d, e1.Watch["Locals.sum"]);
    }

    [Fact]
    public void StaticValidationRejectsInvalidFlowStructures()
    {
        void ExpectInvalid(List<StepDefinition> steps)
        {
            var file = MakeFile(steps, new() { ["x"] = 0d });
            var json = JsonSerializer.Serialize(file, SequenceJson.Options);
            Assert.Throws<InvalidDataException>(() => SequenceJson.Parse(json));
        }

        // Missing End
        ExpectInvalid([Flow("if1", FlowKind.If, f => f.Condition = "true")]);
        // Extra End
        ExpectInvalid([Flow("e1", FlowKind.End)]);
        // Duplicate Else
        ExpectInvalid([Flow("if1", FlowKind.If, f => f.Condition = "true"), Flow("el1", FlowKind.Else), Flow("el2", FlowKind.Else), Flow("e1", FlowKind.End)]);
        // Stray Case
        ExpectInvalid([Flow("c1", FlowKind.Case, f => f.Condition = "1")]);
        // Step between Select and first Case
        ExpectInvalid([Flow("sel", FlowKind.Select, f => f.Condition = "1"), Stmt("bad", "Locals.x = 1"), Flow("c1", FlowKind.Case, f => f.Condition = "1"), Flow("e", FlowKind.End)]);
        // Break outside loop/select
        ExpectInvalid([Flow("b", FlowKind.Break)]);
        // Continue inside Select (not a loop)
        ExpectInvalid([Flow("sel", FlowKind.Select, f => f.Condition = "1"), Flow("c1", FlowKind.Case, f => f.Condition = "1"), Flow("c", FlowKind.Continue), Flow("e", FlowKind.End)]);
        // Goto self
        ExpectInvalid([Flow("g", FlowKind.Goto, target: "g")]);
        // Goto into loop body
        ExpectInvalid([Flow("g", FlowKind.Goto, target: "body"), Flow("w", FlowKind.While, f => f.Condition = "false"), Stmt("body", "Locals.x = 1"), Flow("e", FlowKind.End)]);
        // Disabled End
        ExpectInvalid([Flow("if1", FlowKind.If, f => f.Condition = "true"), Flow("e1", FlowKind.End, enabled: false)]);
        // FlowControl with ModuleKey
        var withModule = Flow("if1", FlowKind.If, f => f.Condition = "true");
        withModule.ModuleKey = "Dmm.MeasureDcVoltage";
        ExpectInvalid([withModule, Flow("e1", FlowKind.End)]);
    }

    [Fact]
    public async Task DemoSampleRunsAndPasses()
    {
        var samplePath = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "samples", "FlowControl_Demo.seq.json");
        var file = SequenceJson.Parse(File.ReadAllText(samplePath));
        var engine = Engine();
        Assert.Equal(StepStatus.Passed, await engine.RunAsync(file, ctx, default));
        // For (1+2+4+5=12) + ForEach (10+20+30=60) = 72, SweepHits = 3, Mode = AUTO_OK
        Assert.Equal("Sum=72,Sweep=3,Mode=AUTO_OK", engine.Watch["Locals.Summary"]);
    }
}
