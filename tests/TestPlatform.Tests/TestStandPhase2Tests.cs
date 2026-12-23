using System.Threading.Channels;
using Xunit;

namespace TestPlatform;

public sealed class TestStandPhase2Tests : IModuleRegistry, IStepModule, IResultSink
{
    public string ModuleKey => "test";
    public string DisplayName => "test";
    public IStepModule Resolve(string key) => this;
    public ValueTask PublishAsync(TestEvent item) => ValueTask.CompletedTask;
    public Task<StepOutput> ExecuteAsync(IReadOnlyDictionary<string, object?> inputs, ExecutionContext context, CancellationToken ct)
        => Task.FromResult(new StepOutput(true, NumericValue: 5.0));

    [Fact]
    public async Task DebugBreakpointStepIntoStepOutStepOverAndWatch()
    {
        var file = new SequenceFile
        {
            Name = "DbgTest",
            Sequences =
            [
                new SequenceDefinition
                {
                    Name = "MainSequence",
                    Locals = new() { ["Val"] = 1d },
                    Main =
                    [
                        new() { Id = "m1", Name = "Init", Type = StepType.Statement, PostExpression = "Locals.Val = 10" },
                        new() { Id = "m2", Name = "CallSub1", Type = StepType.SequenceCall, Target = "Sub" },
                        new() { Id = "m3", Name = "CallSub2", Type = StepType.SequenceCall, Target = "Sub" },
                        new() { Id = "m4", Name = "Done", Type = StepType.Statement, PostExpression = "Locals.Val += 5" }
                    ],
                    Cleanup = [new() { Id = "c1", Name = "Clean", Type = StepType.Statement }]
                },
                new SequenceDefinition
                {
                    Name = "Sub",
                    Locals = new() { ["SubX"] = 42d },
                    Main =
                    [
                        new() { Id = "s1", Name = "SubStep1", Type = StepType.Statement, PostExpression = "Locals.SubX += 1" },
                        new() { Id = "s2", Name = "SubStep2", Type = StepType.Statement }
                    ]
                }
            ]
        };

        var debug = new DebugController();
        debug.Breakpoints.Add("m2");
        var pauses = Channel.CreateUnbounded<DebugPauseInfo>();
        debug.Paused += info => pauses.Writer.TryWrite(info);

        var engine = new ExecutionEngine(this, new(), this, null, debug);
        var runTask = engine.RunAsync(file, new(0, "SN_DBG", Guid.NewGuid(), new InstrumentPool()), default);

        // 1. Hits breakpoint at m2, Locals.Val should already be 10
        var p1 = await pauses.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("m2", p1.StepId);
        Assert.Equal(0, p1.Depth);
        Assert.Equal(10d, p1.Variables["Locals.Val"]);

        // 2. StepInto enters Sub at s1 (depth 1)
        debug.StepInto();
        var p2 = await pauses.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("s1", p2.StepId);
        Assert.Equal(1, p2.Depth);
        Assert.Equal(42d, p2.Variables["Locals.SubX"]);

        // 3. StepOut returns to caller at m3 (depth 0)
        debug.StepOut();
        var p3 = await pauses.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("m3", p3.StepId);
        Assert.Equal(0, p3.Depth);

        // 4. StepOver skips Sub2 internals and pauses at m4 (depth 0)
        debug.StepOver();
        var p4 = await pauses.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("m4", p4.StepId);
        Assert.Equal(0, p4.Depth);

        // 5. Continue runs to completion
        debug.Continue();
        Assert.Equal(StepStatus.Passed, await runTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(15d, engine.Watch["Locals.Val"]);
    }

    [Fact]
    public async Task BatchModelRendezvousSyncAcrossSockets()
    {
        var samplePath = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "samples", "Batch.seq.json");
        var json = File.ReadAllText(samplePath);
        var tmpDir = Path.Combine(Path.GetTempPath(), $"tp_batch_{Guid.NewGuid():N}");
        var tmpSg = Path.Combine(tmpDir, "sg.json");
        try
        {
            using var station = new Station(tmpSg);
            var batch = new RendezvousManager(2);
            var t0 = station.StartAsync(json, 0, "LOT-1", tmpDir, default, batch: batch);
            var t1 = station.StartAsync(json, 1, "LOT-2", tmpDir, default, batch: batch);
            var results = await Task.WhenAll(t0, t1).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.All(results, r => Assert.Equal(StepStatus.Passed, r));
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }
}
