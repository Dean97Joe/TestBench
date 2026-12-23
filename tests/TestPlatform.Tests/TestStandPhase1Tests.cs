using System.Text.Json;
using Xunit;

namespace TestPlatform;

public sealed class TestStandPhase1Tests : IModuleRegistry, IStepModule, IResultSink
{
    readonly List<TestEvent> events = [];
    public string ModuleKey => "test";
    public string DisplayName => "test";
    public IStepModule Resolve(string key) => this;
    public ValueTask PublishAsync(TestEvent item) { events.Add(item); return ValueTask.CompletedTask; }
    public Task<StepOutput> ExecuteAsync(IReadOnlyDictionary<string, object?> inputs, ExecutionContext context, CancellationToken ct)
        => Task.FromResult(new StepOutput(false, NumericValue: 9.9, Message: "sim fail"));

    [Fact]
    public async Task StationGlobalsPersistenceAndSharing()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"tp_sg_{Guid.NewGuid():N}.json");
        try
        {
            var store = new StationGlobalsStore(tmp);
            store.Set("CalFactor", 1.5);
            store.Set("RunCount", 0d);

            var file = new SequenceFile
            {
                Name = "SgTest",
                Sequences =
                [
                    new SequenceDefinition
                    {
                        Name = "MainSequence",
                        Locals = new() { ["Out"] = 0d },
                        Main =
                        [
                            new() { Id = "m1", Name = "UseSg", Type = StepType.Statement, PostExpression = "Locals.Out = StationGlobals.CalFactor * 2; StationGlobals.RunCount += 1" },
                            new() { Id = "m2", Name = "CallSub", Type = StepType.SequenceCall, Target = "Sub" }
                        ]
                    },
                    new SequenceDefinition
                    {
                        Name = "Sub",
                        Main =
                        [
                            new() { Id = "s1", Name = "SubInc", Type = StepType.Statement, PostExpression = "StationGlobals.RunCount += 10" }
                        ]
                    }
                ]
            };

            var engine = new ExecutionEngine(this, new(), this, null, null, store);
            Assert.Equal(StepStatus.Passed, await engine.RunAsync(file, new(0, "SN1", Guid.NewGuid(), new InstrumentPool()), default));
            Assert.Equal(3d, engine.Watch["Locals.Out"]);
            Assert.Equal(11d, store.Snapshot()["RunCount"]);

            // Reload from disk in a fresh store
            var reloaded = new StationGlobalsStore(tmp);
            Assert.Equal(11d, reloaded.Snapshot()["RunCount"]);
            Assert.Equal(1.5, reloaded.Snapshot()["CalFactor"]);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public void StationGlobalsStaticCheckRejectsUndeclared()
    {
        var store = new StationGlobalsStore();
        store.Set("CalFactor", 2.0);
        var file = new SequenceFile
        {
            Name = "SgCheck",
            Sequences =
            [
                new SequenceDefinition
                {
                    Name = "MainSequence",
                    Locals = new() { ["X"] = 0d },
                    Main = [new() { Id = "m1", Name = "ReadMissing", Type = StepType.Statement, PostExpression = "Locals.X = StationGlobals.Missing" }]
                }
            ]
        };
        var engine = new ExecutionEngine(this, new(), this, null, null, store);
        Assert.Throws<InvalidDataException>(() => engine.Check(file));

        file.Sequences[0].Main[0].PostExpression = "Locals.X = StationGlobals.CalFactor";
        engine.Check(file);
    }

    [Fact]
    public async Task StepRunModeSkipForcePassForceFail()
    {
        var file = new SequenceFile
        {
            Name = "RunModeTest",
            Sequences =
            [
                new SequenceDefinition
                {
                    Name = "MainSequence",
                    Locals = new() { ["Hit"] = 0d, ["Cleaned"] = false },
                    Main =
                    [
                        new() { Id = "if1", Name = "SkipBlock", Type = StepType.FlowControl, Flow = new() { Kind = FlowKind.If, Condition = "true" }, RunMode = StepRunMode.Skip },
                        new() { Id = "b1", Name = "InsideSkipped", Type = StepType.Statement, PostExpression = "Locals.Hit += 100" },
                        new() { Id = "e1", Name = "EndSkip", Type = StepType.FlowControl, Flow = new() { Kind = FlowKind.End } },
                        new() { Id = "fp", Name = "ForcePassStep", Type = StepType.PassFail, ModuleKey = "test", RunMode = StepRunMode.ForcePass },
                        new() { Id = "ff", Name = "ForceFailStep", Type = StepType.Statement, RunMode = StepRunMode.ForceFail, OnFail = PostActionType.GotoCleanup },
                        new() { Id = "after", Name = "NeverReached", Type = StepType.Statement, PostExpression = "Locals.Hit += 1" }
                    ],
                    Cleanup = [new() { Id = "c1", Name = "Clean", Type = StepType.Statement, PostExpression = "Locals.Cleaned = true" }]
                }
            ]
        };
        var reopened = SequenceJson.Parse(JsonSerializer.Serialize(file, SequenceJson.Options));
        var engine = new ExecutionEngine(this, new(), this);
        var status = await engine.RunAsync(reopened, new(0, "SN_RM", Guid.NewGuid(), new InstrumentPool()), default);
        Assert.Equal(StepStatus.Failed, status);
        Assert.Equal(0d, engine.Watch["Locals.Hit"]);
        Assert.Equal(true, engine.Watch["Locals.Cleaned"]);
        Assert.Equal("Passed", events.Single(e => e.Id == "fp").Status);
        Assert.Equal("ForcePass", events.Single(e => e.Id == "fp").Message);
        Assert.Equal("Failed", events.Single(e => e.Id == "ff").Status);
        Assert.Equal("ForceFail", events.Single(e => e.Id == "ff").Message);
        Assert.DoesNotContain(events, e => e.Id == "after");
    }

    [Fact]
    public void OldSamplesStillParseAndCheck()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "samples");
        foreach (var name in new[] { "PowerBoard_FT.seq.json", "Batch.seq.json", "FlowControl_Demo.seq.json" })
        {
            var file = SequenceJson.Parse(File.ReadAllText(Path.Combine(root, name)));
            var engine = new ExecutionEngine(this, new(), this, name == "Batch.seq.json" ? new RendezvousManager(2) : null);
            engine.Check(file);
        }
    }
}
