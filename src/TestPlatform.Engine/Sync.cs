using System.Collections.Concurrent;
namespace TestPlatform;

public sealed class LockManager
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.OrdinalIgnoreCase);
    public async Task<IDisposable> AcquireAsync(
        string lockName, TimeSpan timeout, CancellationToken ct)
    {
        var sem = _locks.GetOrAdd(lockName, _ => new SemaphoreSlim(1, 1));
        if (!await sem.WaitAsync(timeout, ct))
            throw new TimeoutException($"等待锁 '{lockName}' 超时");
        return new LockReleaser(sem);
    }
    private sealed class LockReleaser(SemaphoreSlim sem) : IDisposable
    {
        private int _released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                sem.Release();
        }
    }
}

public sealed class RendezvousManager(int count)
{
    readonly Dictionary<string, (int arrivals, TaskCompletionSource gate)> rounds = [];
    readonly object sync = new();
    bool broken;
    public async Task WaitAsync(string key, CancellationToken ct)
    {
        Task wait;
        lock (sync)
        {
            if (broken) throw new InvalidOperationException("批次已中断");
            if (!rounds.TryGetValue(key, out var round)) round = (0, new(TaskCreationOptions.RunContinuationsAsynchronously));
            wait = round.gate.Task;
            if (++round.arrivals == count) { rounds.Remove(key); round.gate.TrySetResult(); }
            else rounds[key] = round;
        }
        try { await wait.WaitAsync(ct); }
        catch { lock (sync) { broken = true; foreach (var r in rounds.Values) r.gate.TrySetCanceled(); } throw; }
    }
}
public sealed record DebugPauseInfo(
    string Sequence, string Section, string StepId, string StepName, int Depth,
    IReadOnlyDictionary<string, object?> Variables);

public sealed class DebugController
{
    readonly object sync = new();
    TaskCompletionSource? gate;
    int stopDepth = -1;
    public HashSet<string> Breakpoints { get; } = [];
    public DebugPauseInfo? CurrentPause { get; private set; }
    public bool IsPaused => CurrentPause != null;
    public event Action<DebugPauseInfo>? Paused;
    public event Action? Resumed;

    public void Pause() { lock (sync) stopDepth = int.MaxValue; }
    public void Continue() => Resume(-1);
    public void StepInto() => Resume(int.MaxValue);
    public void StepOver()
    {
        int d;
        lock (sync) d = CurrentPause?.Depth ?? int.MaxValue;
        Resume(d);
    }
    public void StepOut()
    {
        int d;
        lock (sync) d = Math.Max(-1, (CurrentPause?.Depth ?? 0) - 1);
        Resume(d);
    }
    public void Resume(int nextDepth = -1)
    {
        lock (sync) { stopDepth = nextDepth; gate?.TrySetResult(); gate = null; }
    }
    public Task BeforeAsync(string id, int depth, CancellationToken ct)
        => BeforeAsync("", "", id, id, depth, new Dictionary<string, object?>(), ct);

    public async Task BeforeAsync(string sequence, string section, string id, string name, int depth,
        IReadOnlyDictionary<string, object?> variables, CancellationToken ct)
    {
        Task wait;
        DebugPauseInfo info;
        lock (sync)
        {
            if (depth > stopDepth && !Breakpoints.Contains(id)) return;
            gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            info = new DebugPauseInfo(sequence, section, id, name, depth, variables);
            CurrentPause = info;
            wait = gate.Task;
        }
        Paused?.Invoke(info);
        try { await wait.WaitAsync(ct); }
        finally
        {
            lock (sync)
            {
                CurrentPause = null;
                if (gate?.Task == wait) gate = null;
            }
            Resumed?.Invoke();
        }
    }
}
