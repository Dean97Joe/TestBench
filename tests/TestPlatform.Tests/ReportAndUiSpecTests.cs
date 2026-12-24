using System.Text.Json;
using Xunit;

namespace TestPlatform;

public sealed class ReportAndUiSpecTests : IModuleRegistry, IStepModule, IResultSink
{
    readonly List<TestEvent> events = [];
    public string ModuleKey => "test";
    public string DisplayName => "test";
    public IStepModule Resolve(string key) => this;
    public ValueTask PublishAsync(TestEvent item) { events.Add(item); return ValueTask.CompletedTask; }
    public Task<StepOutput> ExecuteAsync(IReadOnlyDictionary<string, object?> inputs, ExecutionContext context, CancellationToken ct)
        => Task.FromResult(new StepOutput(true, NumericValue: 5.01, Message: "ok"));

    [Fact]
    public void ShowInRunPanelDefaultsAndFlowControlRestriction()
    {
        Assert.True(new StepDefinition { Type = StepType.SequenceCall }.EffectiveShowInRunPanel());
        Assert.True(new StepDefinition { Type = StepType.NumericLimit }.EffectiveShowInRunPanel());
        Assert.True(new StepDefinition { Type = StepType.MultipleNumeric }.EffectiveShowInRunPanel());
        Assert.True(new StepDefinition { Type = StepType.StringValue }.EffectiveShowInRunPanel());
        Assert.True(new StepDefinition { Type = StepType.PassFail }.EffectiveShowInRunPanel());

        Assert.False(new StepDefinition { Type = StepType.Action }.EffectiveShowInRunPanel());
        Assert.False(new StepDefinition { Type = StepType.Statement }.EffectiveShowInRunPanel());
        Assert.False(new StepDefinition { Type = StepType.Wait }.EffectiveShowInRunPanel());
        Assert.False(new StepDefinition { Type = StepType.Label }.EffectiveShowInRunPanel());
        Assert.False(new StepDefinition { Type = StepType.FlowControl, ShowInRunPanel = true }.EffectiveShowInRunPanel());

        Assert.True(new StepDefinition { Type = StepType.Action, ShowInRunPanel = true }.EffectiveShowInRunPanel());
        Assert.False(new StepDefinition { Type = StepType.NumericLimit, ShowInRunPanel = false }.EffectiveShowInRunPanel());

        var bad = new SequenceFile
        {
            Name = "BadFlowShow",
            Sequences =
            [
                new()
                {
                    Name = "MainSequence",
                    Main =
                    [
                        new() { Id = "f1", Name = "If1", Type = StepType.FlowControl, Flow = new() { Kind = FlowKind.If, Condition = "true" }, ShowInRunPanel = true },
                        new() { Id = "f2", Name = "End1", Type = StepType.FlowControl, Flow = new() { Kind = FlowKind.End } }
                    ]
                }
            ]
        };
        var json = JsonSerializer.Serialize(bad, SequenceJson.Options);
        Assert.Throws<InvalidDataException>(() => SequenceJson.Parse(json));
    }

    [Fact]
    public async Task SequenceCallEmitsGroupHeaderAndChildSteps()
    {
        var file = new SequenceFile
        {
            Name = "GroupHeaderTest",
            Sequences =
            [
                new()
                {
                    Name = "MainSequence",
                    Main = [new() { Id = "call1", Name = "5-10 Voltage Test", Type = StepType.SequenceCall, Target = "SubVolt" }]
                },
                new()
                {
                    Name = "SubVolt",
                    Main =
                    [
                        new() { Id = "a1", Name = "HiddenAction", Type = StepType.Action, ModuleKey = "test" },
                        new() { Id = "t1", Name = "Check 5V", Type = StepType.NumericLimit, ModuleKey = "test", Limits = new(4.9, 5.1, "GELE", "V") }
                    ]
                }
            ]
        };
        var engine = new ExecutionEngine(this, new(), this);
        Assert.Equal(StepStatus.Passed, await engine.RunAsync(file, new(0, "SN_GRP", Guid.NewGuid(), new InstrumentPool()), default));

        var visible = events.Where(e => e.Section != "Summary" && e.ShowInRunPanel).ToList();
        Assert.Equal(2, visible.Count);
        Assert.True(visible[0].IsGroupHeader);
        Assert.Equal("----------5-10 Voltage Test", visible[0].Name);
        Assert.Equal("Done", visible[0].Status);

        Assert.Equal("Check 5V", visible[1].Name);
        Assert.Equal("4.9~5.1", visible[1].Spec);
        Assert.Equal("V", visible[1].Unit);
        Assert.Equal(5.01, visible[1].Value);
        Assert.Equal("Passed", visible[1].Status);
    }

    [Fact]
    public async Task PreUutCallbackUpdatesSerialInEventsAndReport()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"tp_preuut_{Guid.NewGuid():N}");
        try
        {
            var file = new SequenceFile
            {
                Name = "PreUutSn",
                Sequences =
                [
                    new()
                    {
                        Name = "MainSequence",
                        Main = [new() { Id = "m1", Name = "VoltCheck", Type = StepType.NumericLimit, ModuleKey = "test", Limits = new(4.9, 5.1, "GELE", "V") }]
                    },
                    new()
                    {
                        Name = "PreUUT",
                        Main = [new() { Id = "p1", Name = "ReadBarcode", Type = StepType.Statement, PostExpression = "Parameters.UutSerialNumber = \"SCAN-999\"" }]
                    }
                ]
            };

            await using var pipe = new ResultPipeline(this, new Reports(dir));
            var engine = new ExecutionEngine(this, new(), pipe);
            Assert.Equal(StepStatus.Passed, await engine.RunAsync(file, new(0, "INIT-000", Guid.NewGuid(), new InstrumentPool()), default));
            await pipe.DisposeAsync();

            Assert.Equal("SCAN-999", engine.Watch["RunState.UutSerialNumber"]);
            var csvPath = Directory.GetFiles(dir, "*.csv").Single();
            Assert.Contains("SCAN-999", Path.GetFileName(csvPath));
            var csv = File.ReadAllText(csvPath);
            Assert.Contains("\"SN\",\"SCAN-999\"", csv);
            Assert.Contains("\"Socket\",\"UUT1\"", csv);
            Assert.Contains("\"Result\",\"PASS\"", csv);
            Assert.Contains("NO,STEP,SPEC,VALUE,UNIT,RESULT", csv);
            Assert.Contains("\"1\",\"VoltCheck\",\"4.9~5.1\",\"5.01\",\"V\",\"Passed\"", csv);

            var htmlPath = Directory.GetFiles(dir, "*.html").Single();
            var html = File.ReadAllText(htmlPath);
            Assert.Contains("SCAN-999", html);
            Assert.Contains("VoltCheck", html);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void GkprojSamplesExistAndParse()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "samples");
        foreach (var name in new[] { "PowerBoard_FT.gkproj", "Batch.gkproj", "FlowControl_Demo.gkproj" })
        {
            var path = Path.Combine(root, name);
            Assert.True(File.Exists(path), "Missing " + path);
            var file = SequenceJson.Parse(File.ReadAllText(path));
            Assert.NotEmpty(file.Sequences);
        }
    }
}
