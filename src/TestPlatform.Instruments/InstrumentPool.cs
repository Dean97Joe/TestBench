namespace TestPlatform;

public sealed class InstrumentPool : IInstruments, IAsyncDisposable
{
    readonly Dictionary<string, IInstrument> devices = new(StringComparer.OrdinalIgnoreCase);
    public async Task AddAsync(string name, IInstrument device, CancellationToken ct)
    {
        try
        {
            await device.ConnectAsync(ct);
            if (!await device.PingAsync(ct)) throw new IOException(name);
            devices.Add(name, device);
        }
        catch { await device.DisposeAsync(); throw; }
    }
    public T Get<T>(string name) where T : IInstrument => (T)devices[name];
    public async ValueTask DisposeAsync()
    {
        List<Exception> errors = [];
        foreach (var device in devices.Values)
        {
            using var limit = new CancellationTokenSource(5000);
            try { await device.ResetAsync(limit.Token); } catch (Exception e) { errors.Add(e); }
            try { await device.DisposeAsync(); } catch (Exception e) { errors.Add(e); }
        }
        devices.Clear();
        if (errors.Count > 0) throw new AggregateException(errors);
    }
}
public sealed class SimPower : IPowerSupply
{
    public bool Enabled { get; set; }
    public Task ConnectAsync(CancellationToken ct) => Task.CompletedTask;
    public Task<bool> PingAsync(CancellationToken ct) => Task.FromResult(true);
    public Task ResetAsync(CancellationToken ct) { Enabled = false; return Task.CompletedTask; }
    public ValueTask DisposeAsync() { Enabled = false; return ValueTask.CompletedTask; }
}
