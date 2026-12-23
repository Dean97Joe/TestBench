namespace TestPlatform;

public sealed class Station : IDisposable
{
    public Registry Plugins { get; } = new();
    public StationGlobalsStore StationGlobals { get; }
    readonly LockManager locks = new();
    readonly NotificationManager notifications = new();
    readonly QueueManager queues = new();

    public Station(string? stationGlobalsPath = null)
    {
        var path = stationGlobalsPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TestPlatform", "StationGlobals.json");
        StationGlobals = new StationGlobalsStore(path);
    }

    public void Check(string json, bool batch = false, string? startAt = null)
    {
        var file = SequenceJson.Parse(json);
        new ExecutionEngine(Plugins, locks, new Observer(null), batch ? new RendezvousManager(1) : null, null, StationGlobals).Check(file, startAt);
    }
    sealed class Observer(IProgress<TestEvent>? observer) : IResultSink
    {
        public ValueTask PublishAsync(TestEvent item) { observer?.Report(item); return ValueTask.CompletedTask; }
    }
    public async Task<StepStatus> StartAsync(string json, int socket, string sn, string folder, CancellationToken ct,
        IProgress<TestEvent>? progress = null, RendezvousManager? batch = null, DebugController? debug = null, string? startAt = null,
        Func<string, string, string[], CancellationToken, Task<int>>? popupHandler = null)
    {
        if (string.IsNullOrWhiteSpace(sn)) throw new ArgumentException("请输入 SN");
        var file = SequenceJson.Parse(json);
        await using var pool = new InstrumentPool();
        await pool.AddAsync("PSU_01", new SimPower(), ct);
        await using var bus = new ResultPipeline(new Observer(progress), new Reports(folder));
        var engine = new ExecutionEngine(Plugins, locks, bus, batch, debug, StationGlobals, notifications, queues, popupHandler);
        return await engine.RunAsync(file, new(socket, sn, Guid.NewGuid(), pool), ct, startAt);
    }
    public void Dispose() => Plugins.Dispose();
}
