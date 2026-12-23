using Xunit;
namespace TestPlatform;

public sealed class EngineTests : IModuleRegistry, IStepModule, IResultSink
{
    readonly List<TestEvent> events = [];
    readonly ExecutionContext ctx = new(0, "A", Guid.NewGuid(), new InstrumentPool());
    readonly SequenceFile file = SequenceJson.Parse(File.ReadAllText(SequenceJson.Sample));
    SequenceDefinition Seq => file.Sequences[0];
    public string ModuleKey => "test";
    public string DisplayName => "test";
    public IStepModule Resolve(string key) => this;
    public ValueTask PublishAsync(TestEvent item) { events.Add(item); return ValueTask.CompletedTask; }
    Func<CancellationToken, Task<double>> read = _ => Task.FromResult(5.0);
    bool failCleanup;
    public async Task<StepOutput> ExecuteAsync(IReadOnlyDictionary<string, object?> inputs, ExecutionContext context, CancellationToken ct)
    {
        if (inputs.TryGetValue("Enable", out var enabled))
        {
            if (enabled is false && failCleanup) throw new IOException("reset");
            return new();
        }
        return new(NumericValue: await read(ct));
    }
    [Fact]
    public void RecursiveSequence()
    {
        Seq.Main.Add(new(){Name="recursive",Type=StepType.SequenceCall,Target=Seq.Name});
        string json=System.Text.Json.JsonSerializer.Serialize(file,SequenceJson.Options);
        Assert.Throws<InvalidDataException>(()=>SequenceJson.Parse(json));
    }
    [Fact]
    public async Task ChildMapping()
    {
        Seq.Main.Clear();
        Seq.Main.Add(new(){Name="call",Type=StepType.SequenceCall,Target="Sub",Inputs={{"x",2d}},OutputMappings={{"x","Locals.Power"}}});
        file.Sequences.Add(new(){Name="Sub",Main=[new(){Name="inc",Type=StepType.Statement,PostExpression="Parameters.x += 1"}]});
        var e=Engine();
        Assert.Equal(StepStatus.Passed,await e.RunAsync(file,ctx,default));
        Assert.Equal(3d,e.Watch["Locals.Power"]);
    }
    [Fact]
    public async Task CancelPaused()
    {
        using var c=new CancellationTokenSource();
        var debug=new DebugController();
        debug.Breakpoints.Add("m1");
        var run=new ExecutionEngine(this,new(),this,null,debug).RunAsync(file,ctx,c.Token);
        Assert.False(run.IsCompleted);
        c.Cancel();
        Assert.Equal(StepStatus.Terminated,await run);
        Assert.Equal("Cleanup",events[^2].Section);
    }
    ExecutionEngine Engine() => new(this, new(), this);
    SequenceDefinition AddCallback(CallbackId id, string? expression = null)
    {
        var seq = new SequenceDefinition { Name = id.ToString(), Main =
            [new() { Name = id.ToString(), Type = StepType.Statement, PostExpression = expression }] };
        file.Sequences.Add(seq);
        return seq;
    }

    [Fact]
    public async Task CallbackOrderAndIsolation()
    {
        Assert.Equal(30, SequenceCallbacks.All.Count);
        Assert.Equal(10, SequenceCallbacks.All.Count(id => id.Category() == "Engine Callback"));
        foreach (var id in SequenceCallbacks.All.Where(id => id != CallbackId.MainSequence)) AddCallback(id);
        var json = System.Text.Json.JsonSerializer.Serialize(file, SequenceJson.Options);
        var reopened = SequenceJson.Parse(json);
        var engine = Engine();
        engine.Check(reopened);
        Assert.Empty(events);
        Assert.Equal(StepStatus.Passed, await engine.RunAsync(reopened, ctx, default));
        Assert.Equal("SequenceFileLoad", events.First().Sequence);
        Assert.Equal("SequenceFileUnload", events[^2].Sequence);
        Assert.Equal("Summary", events.Last().Section);
        Assert.Equal(4, events.Count(e => e.Sequence == "SequenceFilePreStep"));
        Assert.Equal(4, events.Count(e => e.Sequence == "SequenceFilePostStep"));
        Assert.Equal(4, events.Count(e => e.Sequence == "SequenceFilePostResultListEntry"));
        Assert.Equal(4, events.Count(e => e.Sequence == "ModifyReportEntry"));
        Assert.DoesNotContain(events, e => e.Sequence.EndsWith("Interactive"));
        Assert.DoesNotContain(events, e => e.Sequence.EndsWith("Failure") || e.Sequence.EndsWith("RuntimeError"));
        var model = events.Select(e => e.Sequence).Distinct().Where(n => SequenceCallbacks.Match(n)?.Category() == "Model Callback");
        Assert.Equal(20, model.Count());
    }

    [Fact]
    public async Task NamedCallbackSharesGlobalsOnly()
    {
        file.FileGlobals["Count"] = 0d;
        var before = AddCallback(CallbackId.PreMainSequence, "FileGlobals.Count += 1");
        before.Name = "preMainSequence";
        before.Locals["Power"] = 123d;
        AddCallback(CallbackId.SequenceFilePostStep, "FileGlobals.Count += Parameters.Attempt");
        AddCallback(CallbackId.PostMainSequence, "FileGlobals.Count += 5");
        var engine = Engine();
        Assert.Equal(StepStatus.Passed, await engine.RunAsync(file, ctx, default));
        Assert.Equal(10d, engine.Watch["FileGlobals.Count"]);
        Assert.Equal(7.5d, engine.Watch["Locals.Power"]);
        Assert.Equal(0d, file.FileGlobals["Count"]);
        AddCallback(CallbackId.PreMainSequence);
        Assert.Throws<InvalidDataException>(() => SequenceJson.Parse(System.Text.Json.JsonSerializer.Serialize(file, SequenceJson.Options)));
    }

    [Fact]
    public async Task CallbackFailureAndErrorPaths()
    {
        AddCallback(CallbackId.SequenceFilePostStepFailure);
        AddCallback(CallbackId.SequenceFilePostStepRuntimeError);
        AddCallback(CallbackId.ProcessCleanup);
        read = _ => Task.FromResult(6d);
        Assert.Equal(StepStatus.Failed, await Engine().RunAsync(file, ctx, default));
        Assert.Equal(3, events.Count(e => e.Sequence == "SequenceFilePostStepFailure"));
        Assert.DoesNotContain(events, e => e.Sequence == "SequenceFilePostStepRuntimeError");
        events.Clear();
        read = _ => throw new IOException();
        Assert.Equal(StepStatus.Error, await Engine().RunAsync(file, ctx, default));
        Assert.Single(events, e => e.Sequence == "SequenceFilePostStepRuntimeError");
        Assert.Equal("ProcessCleanup", events[^2].Sequence);
    }

    [Fact]
    public async Task CallbackCannotBlockCleanup()
    {
        AddCallback(CallbackId.SequenceFilePreStep).Main[0].StatusExpression = "false";
        AddCallback(CallbackId.ProcessCleanup);
        AddCallback(CallbackId.SequenceFileUnload);
        Assert.Equal(StepStatus.Failed, await Engine().RunAsync(file, ctx, default));
        Assert.DoesNotContain(events, e => e.Id == "s1");
        Assert.Contains(events, e => e.Id == "c1");
        Assert.Equal("ProcessCleanup", events[^3].Sequence);
        Assert.Equal("SequenceFileUnload", events[^2].Sequence);
    }

    [Fact]
    public async Task InteractiveCallbacksOnlyOnStandaloneRun()
    {
        AddCallback(CallbackId.PreUUT);
        AddCallback(CallbackId.SequenceFilePreInteractive);
        AddCallback(CallbackId.SequenceFilePostInteractive);
        file.Sequences.Add(new() { Name = "Diagnostic", Main = [new() { Name = "test", Type = StepType.Statement }] });
        Assert.Equal(StepStatus.Passed, await Engine().RunAsync(file, ctx, default, "Diagnostic"));
        Assert.Equal(new[] { "SequenceFilePreInteractive", "Diagnostic", "SequenceFilePostInteractive", "Diagnostic" },
            events.Select(e => e.Sequence));
    }
    [Fact]
    public async Task RenamedEntryAndRunSelection()
    {
        Seq.Name = file.EntrySequence = "BoardTest";
        file.Sequences.Add(new()
        {
            Name = "Diagnostic",
            Main = [new() { Name = "diagnose", Type = StepType.Statement }],
            Cleanup = [new() { Name = "reset", Type = StepType.Statement }]
        });
        var reopened = SequenceJson.Parse(System.Text.Json.JsonSerializer.Serialize(file, SequenceJson.Options));
        var engine = Engine();
        Assert.Equal(StepStatus.Passed, await engine.RunAsync(reopened, ctx, default, "Diagnostic"));
        Assert.All(events, row => Assert.Equal("Diagnostic", row.Sequence));
        Assert.Equal("Cleanup", events[^2].Section);
        Assert.Equal("Summary", events[^1].Section);
        events.Clear();
        Assert.Equal(StepStatus.Passed, await engine.RunAsync(reopened, ctx, default));
        Assert.All(events, row => Assert.Equal("BoardTest", row.Sequence));
    }
    [Fact]
    public void RejectInvalidEntryAndStandaloneParameters()
    {
        file.Sequences.Add(new() { Name = "Sub", Main = [new()
            { Name = "requires caller", Type = StepType.Statement, PostExpression = "Parameters.x += 1" }] });
        var engine = Engine();
        engine.Check(file);
        Assert.Throws<InvalidDataException>(() => engine.Check(file, "Sub"));
        Assert.Throws<InvalidDataException>(() => engine.Check(file, "Missing"));
        file.EntrySequence = "Missing";
        Assert.Throws<InvalidDataException>(() => SequenceJson.Parse(System.Text.Json.JsonSerializer.Serialize(file, SequenceJson.Options)));
        Assert.Empty(events);
    }
    [Fact]
    public async Task Nominal()
    {
        var e = Engine();
        Assert.Equal(StepStatus.Passed, await e.RunAsync(file, ctx, default));
        Assert.Equal("Vout=5.00V, Power=7.50W", e.Watch["Locals.SummaryLog"]);
        Assert.Equal("Cleanup", events[^2].Section);
    }
    [Fact]
    public async Task ExceptionStillCleans()
    {
        read = _ => throw new IOException();
        Assert.Equal(StepStatus.Error, await Engine().RunAsync(file, ctx, default));
        Assert.Equal("Passed", events.Single(x => x.Id == "c1").Status);
    }
    [Fact]
    public async Task StopStillCleans()
    {
        using var c = new CancellationTokenSource();
        read = t => { c.Cancel(); t.ThrowIfCancellationRequested(); return Task.FromResult(5d); };
        Assert.Equal(StepStatus.Terminated, await Engine().RunAsync(file, ctx, c.Token));
        Assert.Equal("Passed", events.Single(x => x.Id == "c1").Status);
    }
    [Fact]
    public async Task Timeout()
    {
        Seq.Main[0].TimeoutMs = 20;
        read = async t => { await Task.Delay(5000, t); return 0; };
        Assert.Equal(StepStatus.Error, await Engine().RunAsync(file, ctx, default));
        Assert.Equal("Cleanup", events[^2].Section);
    }
    [Fact]
    public async Task RetryAndJump()
    {
        read = _ => Task.FromResult(5.11);
        Assert.Equal(StepStatus.Failed, await Engine().RunAsync(file, ctx, default));
        Assert.Equal(3, events.Count(e => e.Id == "m1"));
        Assert.DoesNotContain(events, e => e.Id == "m2");
        Assert.Equal("Cleanup", events[^2].Section);
    }
    [Fact]
    public async Task Recovered()
    {
        int n = 0; read = _ => Task.FromResult(++n == 1 ? 4.8 : 4.9);
        Assert.Equal(StepStatus.Passed, await Engine().RunAsync(file, ctx, default));
        Assert.Equal(2, n);
    }
    [Fact]
    public async Task CleanupFailure()
    {
        failCleanup = true;
        Seq.Cleanup.Add(new() { Name = "after", Type = StepType.Statement });
        Assert.Equal(StepStatus.Error, await Engine().RunAsync(file, ctx, default));
        Assert.Equal("after", events[^2].Name);
    }
    [Theory]
    [InlineData("File.Delete(1)")]
    [InlineData("Locals.Vot > 1")]
    [InlineData("(1 > 2")]
    public void CheckRejects(string expression)
    {
        Seq.Main[0].Precondition = expression;
        Assert.Throws<InvalidDataException>(() => Engine().Check(file));
        Assert.Empty(events);
    }
    [Fact]
    public async Task LockTimeout()
    {
        var locks = new LockManager();
        var lease = await locks.AcquireAsync("DMM", TimeSpan.FromSeconds(1), default);
        await Assert.ThrowsAsync<TimeoutException>(() => locks.AcquireAsync("dmm", TimeSpan.FromMilliseconds(20), default));
        lease.Dispose(); lease.Dispose();
        using var next = await locks.AcquireAsync("DMM", TimeSpan.Zero, default);
    }
    [Fact]
    public async Task Rendezvous()
    {
        var batch = new RendezvousManager(2);
        using var c = new CancellationTokenSource(1000);
        for (int i = 0; i < 3; i++)
        {
            var first = batch.WaitAsync("ready", c.Token);
            Assert.False(first.IsCompleted);
            await Task.WhenAll(first, batch.WaitAsync("ready", c.Token));
        }
    }
    [Fact]
    public async Task ParallelReports()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        using var station = new Station();
        string json = File.ReadAllText(SequenceJson.Sample);
        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(i => station.StartAsync(json, i, "=A,<b>", dir, default)));
        Assert.All(results, r => Assert.Equal(StepStatus.Passed, r));
        Assert.Equal(2, Directory.GetFiles(dir, "*.html").Length);
        Assert.Equal(2, Directory.GetFiles(dir, "*.csv").Length);
        foreach (var path in Directory.GetFiles(dir))
        {
            var text = File.ReadAllText(path);
            Assert.Contains(path.EndsWith("html") ? "&lt;b&gt;" : "'=A,", text);
            File.Delete(path);
        }
        Directory.Delete(dir);
    }
}
