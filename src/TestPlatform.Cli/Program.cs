using TestPlatform;

try
{
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    var json = await File.ReadAllTextAsync(args.ElementAtOrDefault(0) ?? SequenceJson.Sample);
    var serial = args.ElementAtOrDefault(1) ?? "DEMO";
    int count = args.Length > 2 ? int.Parse(args[2]) : 1;
    if (count is < 1 or > 160) throw new ArgumentException("工位数范围 1~160");
    var mode = args.ElementAtOrDefault(3) ?? "parallel";
    if (mode is not ("batch" or "parallel" or "check")) throw new ArgumentException("模式应为 batch / parallel / check");
    using var station = new Station();
    station.Check(json, mode == "batch");
    if (mode == "check") { Console.WriteLine("序列结构、模块与表达式语法检查通过"); return 0; }
    var batch = mode == "batch" ? new RendezvousManager(count) : null;
    var dir = Path.GetFullPath("reports");
    Console.WriteLine("模拟模式 · " + dir);
    var states = await Task.WhenAll(Enumerable.Range(0, count).Select(async i =>
    {
        var status = await station.StartAsync(json, i, count == 1 ? serial : $"{serial}-{i + 1}", dir, stop.Token, new Log(), batch);
        return status;
    }));
    return states.All(s => s == StepStatus.Passed) ? 0 : 1;
}
catch (Exception e) { Console.Error.WriteLine(e.Message); return 2; }
sealed class Log : IProgress<TestEvent>
{
    public void Report(TestEvent e) => Console.WriteLine($"[{e.Socket}] {e.Section} {e.Name} #{e.Attempt} {e.Status} {e.Value} {e.Message}");
}
