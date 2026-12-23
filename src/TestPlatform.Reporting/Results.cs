using System.Globalization;
using System.Net;
using System.Text;
using System.Threading.Channels;
namespace TestPlatform;

public sealed class ResultPipeline(params IResultSink[] sinks) : IResultSink, IAsyncDisposable
{
    readonly Channel<TestEvent> queue = Channel.CreateUnbounded<TestEvent>();
    Task? worker;
    public ValueTask PublishAsync(TestEvent e)
    {
        worker ??= Task.Run(Drain);
        return queue.Writer.WriteAsync(e);
    }
    async Task Drain()
    {
        List<Exception> errors = [];
        await foreach (var row in queue.Reader.ReadAllAsync())
            foreach (var sink in sinks)
                try { await sink.PublishAsync(row); } catch (Exception e) { errors.Add(e); }
        if (errors.Count > 0) throw new AggregateException(errors);
    }
    public async ValueTask DisposeAsync() { queue.Writer.Complete(); if (worker != null) await worker; }
}
public sealed class Reports(string folder) : IResultSink
{
    readonly List<TestEvent> rows = [];
    static string Quote(string s)
    {
        if (s.TrimStart().Length > 0 && "=+-@".Contains(s.TrimStart()[0])) s = "'" + s;
        return "\"" + s.Replace("\"", "\"\"") + "\"";
    }
    static string[] Fields(TestEvent e) => [e.Time.ToString("o"), e.RunId.ToString(), e.Socket.ToString(), e.Serial, e.Sequence, e.Section, e.Id, e.Name, e.Attempt.ToString(), e.Status, e.Value?.ToString(CultureInfo.InvariantCulture) ?? "", e.Message, e.DurationMs.ToString("F2", CultureInfo.InvariantCulture)];
    public async ValueTask PublishAsync(TestEvent e)
    {
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, e.RunId.ToString("N"));
        const string header = "Time,ExecutionId,Socket,SN,Sequence,Section,Id,Step,Attempt,Status,Value,Message,DurationMs";
        if (rows.Count == 0) await File.WriteAllTextAsync(path + ".csv", header + "\r\n", Encoding.UTF8);
        rows.Add(e);
        await File.AppendAllTextAsync(path + ".csv", string.Join(",", Fields(e).Select(Quote)) + "\r\n");
        if (e.Section != "Summary") return;
        var html = new StringBuilder("<meta charset=utf-8><style>body{font:14px Segoe UI;color:#17344a}td,th{padding:8px;border-bottom:1px solid #ddd}.Failed,.Error,.Terminated{background:#ffd0d2}</style>");
        html.Append($"<h1>{WebUtility.HtmlEncode(e.Serial)} · {e.Status}</h1><p>尝试记录 {rows.Count - 1} · 失败或错误 {rows.Count(r => r.Section != "Summary" && r.Status is "Failed" or "Error")}</p><table><tr>");
        foreach (var h in header.Split(',')) html.Append($"<th>{h}</th>");
        html.Append("</tr>");
        foreach (var row in rows)
        {
            html.Append($"<tr class='{row.Status}'>");
            foreach (var field in Fields(row)) html.Append($"<td>{WebUtility.HtmlEncode(field)}</td>");
            html.Append("</tr>");
        }
        await File.WriteAllTextAsync(path + ".html", html + "</table>");
    }
}
