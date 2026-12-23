using System.Text.Json;
using Xunit;

namespace TestPlatform;

public sealed class TestStandPhase3Tests : IModuleRegistry, IStepModule, IResultSink
{
    public string ModuleKey => "test";
    public string DisplayName => "test";
    public IStepModule Resolve(string key) => this;
    public ValueTask PublishAsync(TestEvent item) => ValueTask.CompletedTask;
    public Task<StepOutput> ExecuteAsync(IReadOnlyDictionary<string, object?> inputs, ExecutionContext context, CancellationToken ct)
        => Task.FromResult(new StepOutput(true));

    [Fact]
    public async Task WaitDelaysAndCancelsCleanly()
    {
        var fast = new SequenceFile
        {
            Name = "WaitFast",
            Sequences = [new() { Name = "MainSequence", Main = [new() { Id = "w1", Name = "Wait10ms", Type = StepType.Wait, Inputs = { ["DurationMs"] = 10d } }] }]
        };
        var e1 = new ExecutionEngine(this, new(), this);
        Assert.Equal(StepStatus.Passed, await e1.RunAsync(fast, new(0, "W1", Guid.NewGuid(), new InstrumentPool()), default));

        var slow = new SequenceFile
        {
            Name = "WaitCancel",
            Sequences =
            [
                new()
                {
                    Name = "MainSequence",
                    Locals = new() { ["Cleaned"] = false },
                    Main = [new() { Id = "w1", Name = "WaitLong", Type = StepType.Wait, Inputs = { ["DurationMs"] = 5000d } }],
                    Cleanup = [new() { Id = "c1", Name = "Clean", Type = StepType.Statement, PostExpression = "Locals.Cleaned = true" }]
                }
            ]
        };
        using var cts = new CancellationTokenSource(40);
        var e2 = new ExecutionEngine(this, new(), this);
        Assert.Equal(StepStatus.Terminated, await e2.RunAsync(slow, new(0, "W2", Guid.NewGuid(), new InstrumentPool()), cts.Token));
        Assert.Equal(true, e2.Watch["Locals.Cleaned"]);
    }

    [Fact]
    public async Task MessagePopupDefaultAndHandler()
    {
        var file = new SequenceFile
        {
            Name = "PopupTest",
            Sequences =
            [
                new()
                {
                    Name = "MainSequence",
                    Locals = new() { ["Choice"] = 0d },
                    Main =
                    [
                        new()
                        {
                            Id = "p1", Name = "Confirm", Type = StepType.MessagePopup,
                            Inputs = { ["Title"] = "确认", ["Message"] = "继续?", ["Buttons"] = new object[] { "Yes", "No" }, ["DefaultButton"] = 1d },
                            OutputMappings = { ["ButtonHit"] = "Locals.Choice" }
                        }
                    ]
                }
            ]
        };
        var eDefault = new ExecutionEngine(this, new(), this);
        Assert.Equal(StepStatus.Passed, await eDefault.RunAsync(file, new(0, "P1", Guid.NewGuid(), new InstrumentPool()), default));
        Assert.Equal(1d, eDefault.Watch["Locals.Choice"]);

        var eCustom = new ExecutionEngine(this, new(), this, popupHandler: (_, _, buttons, _) =>
        {
            Assert.Equal(2, buttons.Length);
            return Task.FromResult(2);
        });
        Assert.Equal(StepStatus.Passed, await eCustom.RunAsync(file, new(0, "P2", Guid.NewGuid(), new InstrumentPool()), default));
        Assert.Equal(2d, eCustom.Watch["Locals.Choice"]);
    }

    [Fact]
    public async Task NotificationCrossSocketSync()
    {
        var notify = new NotificationManager();
        var waiter = new SequenceFile
        {
            Name = "Waiter",
            Sequences = [new() { Name = "MainSequence", Main = [new() { Id = "n1", Name = "WaitSig", Type = StepType.Notification, Target = "Ready", Inputs = { ["Operation"] = "Wait" } }] }]
        };
        var setter = new SequenceFile
        {
            Name = "Setter",
            Sequences = [new() { Name = "MainSequence", Main = [new() { Id = "n2", Name = "SetSig", Type = StepType.Notification, Target = "Ready", Inputs = { ["Operation"] = "Set" } }] }]
        };

        var eWait = new ExecutionEngine(this, new(), this, notifications: notify);
        var eSet = new ExecutionEngine(this, new(), this, notifications: notify);
        var waitTask = eWait.RunAsync(waiter, new(0, "N0", Guid.NewGuid(), new InstrumentPool()), default);
        await Task.Delay(20);
        Assert.False(waitTask.IsCompleted);
        Assert.Equal(StepStatus.Passed, await eSet.RunAsync(setter, new(1, "N1", Guid.NewGuid(), new InstrumentPool()), default));
        Assert.Equal(StepStatus.Passed, await waitTask.WaitAsync(TimeSpan.FromSeconds(5)));

        notify.Clear("Ready");
    }

    [Fact]
    public async Task QueueCrossSocketPassValueAndFlush()
    {
        var queues = new QueueManager();
        var producer = new SequenceFile
        {
            Name = "Producer",
            Sequences = [new() { Name = "MainSequence", Main = [new() { Id = "q1", Name = "Push", Type = StepType.Queue, Target = "DataQ", Inputs = { ["Operation"] = "Enqueue", ["Value"] = "PAYLOAD_42" } }] }]
        };
        var consumer = new SequenceFile
        {
            Name = "Consumer",
            Sequences =
            [
                new()
                {
                    Name = "MainSequence",
                    Locals = new() { ["Received"] = "" },
                    Main = [new() { Id = "q2", Name = "Pop", Type = StepType.Queue, Target = "DataQ", Inputs = { ["Operation"] = "Dequeue" }, OutputMappings = { ["Value"] = "Locals.Received" } }]
                }
            ]
        };

        var eProd = new ExecutionEngine(this, new(), this, queues: queues);
        var eCons = new ExecutionEngine(this, new(), this, queues: queues);
        var consTask = eCons.RunAsync(consumer, new(0, "Q0", Guid.NewGuid(), new InstrumentPool()), default);
        Assert.Equal(StepStatus.Passed, await eProd.RunAsync(producer, new(1, "Q1", Guid.NewGuid(), new InstrumentPool()), default));
        Assert.Equal(StepStatus.Passed, await consTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("PAYLOAD_42", eCons.Watch["Locals.Received"]);

        queues.Enqueue("DataQ", "stale");
        queues.Flush("DataQ");
    }

    [Fact]
    public void StaticValidationRejectsBlockingInCleanupAndInvalidFields()
    {
        void ExpectInvalid(SequenceFile file)
        {
            var json = JsonSerializer.Serialize(file, SequenceJson.Options);
            Assert.Throws<InvalidDataException>(() => SequenceJson.Parse(json));
        }

        ExpectInvalid(new SequenceFile
        {
            Name = "BadCleanupNotify",
            Sequences = [new() { Name = "MainSequence", Main = [new() { Id = "m1", Name = "ok", Type = StepType.Statement }], Cleanup = [new() { Id = "c1", Name = "bad", Type = StepType.Notification, Target = "S1", Inputs = { ["Operation"] = "Wait" } }] }]
        });
        ExpectInvalid(new SequenceFile
        {
            Name = "BadCleanupQueue",
            Sequences = [new() { Name = "MainSequence", Main = [new() { Id = "m1", Name = "ok", Type = StepType.Statement }], Cleanup = [new() { Id = "c1", Name = "bad", Type = StepType.Queue, Target = "Q1", Inputs = { ["Operation"] = "Dequeue" } }] }]
        });
        ExpectInvalid(new SequenceFile
        {
            Name = "BadWaitModule",
            Sequences = [new() { Name = "MainSequence", Main = [new() { Id = "m1", Name = "bad", Type = StepType.Wait, ModuleKey = "Dmm.MeasureDcVoltage" }] }]
        });
    }
}
