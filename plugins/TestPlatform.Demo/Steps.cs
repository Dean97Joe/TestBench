namespace TestPlatform;

public sealed class Supply : IStepModule
{
    public string ModuleKey => "PowerSupply.SetOutput";
    public string DisplayName => "模拟电源";
    public async Task<StepOutput> ExecuteAsync(IReadOnlyDictionary<string, object?> inputs, ExecutionContext context, CancellationToken ct)
    {
        await Task.Delay(100, ct);
        var enabled = (bool)inputs["Enable"]!;
        context.Instruments.Get<IPowerSupply>("PSU_01").Enabled = enabled;
        return new(Message: enabled ? "模拟上电" : "模拟断电");
    }
}
public sealed class Meter : IStepModule
{
    public string ModuleKey => "Dmm.MeasureDcVoltage";
    public string DisplayName => "模拟万用表";
    public async Task<StepOutput> ExecuteAsync(IReadOnlyDictionary<string, object?> inputs, ExecutionContext context, CancellationToken ct)
    {
        await Task.Delay(500, ct);
        if (!context.Instruments.Get<IPowerSupply>("PSU_01").Enabled) throw new IOException("模拟电源未开启");
        double value = inputs.TryGetValue("SimVoltage", out var v) ? (double)v! : 5.02;
        return new(NumericValue: value, Data: new Dictionary<string, object?> { { "Value", value } }, Message: "模拟测量");
    }
}
