namespace TestPlatform;

public interface IStepModule
{
    string ModuleKey { get; }
    string DisplayName { get; }
    Task<StepOutput> ExecuteAsync(
        IReadOnlyDictionary<string, object?> inputs,
        ExecutionContext context,
        CancellationToken ct);
}
public sealed record StepOutput(
    bool Passed = true,
    double? NumericValue = null,
    string? StringValue = null,
    IReadOnlyDictionary<string, object?>? Data = null,
    string? Message = null);

public interface IInstrument : IAsyncDisposable
{
    Task ConnectAsync(CancellationToken ct);
    Task ResetAsync(CancellationToken ct);
    Task<bool> PingAsync(CancellationToken ct);
}
public interface IInstruments { T Get<T>(string name) where T : IInstrument; }
public interface IPowerSupply : IInstrument { bool Enabled { get; set; } }
public record ExecutionContext(int SocketIndex, string UutSerialNumber, Guid ExecutionId, IInstruments Instruments);
public record TestEvent(Guid RunId, int Socket, string Serial, string Sequence, string Section, string Id,
    string Name, int Attempt, string Status, double? Value, string Message, DateTimeOffset Time, double DurationMs,
    string Spec = "", string Unit = "", bool ShowInRunPanel = true, bool IsGroupHeader = false);
public interface IResultSink { ValueTask PublishAsync(TestEvent item); }
public interface IModuleRegistry { IStepModule Resolve(string key); }
