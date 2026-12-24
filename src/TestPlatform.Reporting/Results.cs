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
    public async ValueTask DisposeAsync() { queue.Writer.TryComplete(); if (worker != null) await worker; }
}

public sealed record ReportRow(int No, string Step, string Spec, string Value, string Unit, string Result);

public sealed record ReportDocument(
    Guid RunId, int Socket, string Serial, string Sequence,
    DateTimeOffset StartTime, DateTimeOffset EndTime, double DurationSeconds,
    string OverallStatus, IReadOnlyList<ReportRow> Rows);

public interface IReportGenerator
{
    string Extension { get; }
    Task WriteAsync(ReportDocument doc, string filePath, CancellationToken ct = default);
}

public sealed class CsvReportGenerator : IReportGenerator
{
    public string Extension => ".csv";

    internal static string Quote(string s)
    {
        if (s.TrimStart().Length > 0 && "=+-@".Contains(s.TrimStart()[0])) s = "'" + s;
        return "\"" + s.Replace("\"", "\"\"") + "\"";
    }

    static string Line(params string[] cols) => string.Join(",", cols.Select(Quote));

    public Task WriteAsync(ReportDocument doc, string filePath, CancellationToken ct = default)
    {
        var sb = new StringBuilder();
        var passFail = doc.OverallStatus == "Passed" ? "PASS" : doc.OverallStatus == "Failed" ? "FAIL" : doc.OverallStatus.ToUpperInvariant();
        sb.AppendLine(Line("SN", doc.Serial));
        sb.AppendLine(Line("Socket", $"UUT{doc.Socket + 1}"));
        sb.AppendLine(Line("Sequence", doc.Sequence));
        sb.AppendLine(Line("StartTime", doc.StartTime.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)));
        sb.AppendLine(Line("EndTime", doc.EndTime.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)));
        sb.AppendLine(Line("Duration(s)", doc.DurationSeconds.ToString("F2", CultureInfo.InvariantCulture)));
        sb.AppendLine(Line("Result", passFail));
        sb.AppendLine();
        sb.AppendLine("NO,STEP,SPEC,VALUE,UNIT,RESULT");
        foreach (var row in doc.Rows)
            sb.AppendLine(Line(row.No.ToString(CultureInfo.InvariantCulture), row.Step, row.Spec, row.Value, row.Unit, row.Result));
        return AtomicWriteAsync(filePath, sb.ToString(), ct);
    }

    internal static async Task AtomicWriteAsync(string path, string content, CancellationToken ct)
    {
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(tmp, content, new UTF8Encoding(true), ct);
            File.Move(tmp, path, true);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }
}

public sealed class HtmlReportGenerator : IReportGenerator
{
    public string Extension => ".html";

    public Task WriteAsync(ReportDocument doc, string filePath, CancellationToken ct = default)
    {
        var passFail = doc.OverallStatus == "Passed" ? "PASS" : doc.OverallStatus == "Failed" ? "FAIL" : doc.OverallStatus.ToUpperInvariant();
        var sb = new StringBuilder();
        sb.Append("<meta charset=utf-8><style>body{font:14px Segoe UI;color:#17344a;margin:18px}table{border-collapse:collapse;width:100%;margin-top:12px}td,th{padding:7px 10px;border:1px solid #b9d5ee;text-align:left}th{background:#eef4fa}.Passed,.Done{background:#29e029;font-weight:600}.Failed,.Error,.Terminated{background:#ff1a1a;color:#fff;font-weight:600}.meta td{border:none;padding:3px 12px 3px 0}</style>");
        sb.Append($"<h1>{WebUtility.HtmlEncode(doc.Serial)} · {WebUtility.HtmlEncode(passFail)}</h1>");
        sb.Append("<table class='meta'>");
        sb.Append($"<tr><td><b>Socket:</b> UUT{doc.Socket + 1}</td><td><b>Sequence:</b> {WebUtility.HtmlEncode(doc.Sequence)}</td><td><b>Duration(s):</b> {doc.DurationSeconds.ToString("F2", CultureInfo.InvariantCulture)}</td></tr>");
        sb.Append($"<tr><td><b>StartTime:</b> {doc.StartTime:yyyy-MM-dd HH:mm:ss.fff}</td><td><b>EndTime:</b> {doc.EndTime:yyyy-MM-dd HH:mm:ss.fff}</td><td><b>Items:</b> {doc.Rows.Count}</td></tr>");
        sb.Append("</table><table><tr><th>NO</th><th>STEP</th><th>SPEC</th><th>VALUE</th><th>UNIT</th><th>RESULT</th></tr>");
        foreach (var r in doc.Rows)
        {
            sb.Append("<tr>");
            sb.Append($"<td>{r.No}</td><td>{WebUtility.HtmlEncode(r.Step)}</td><td>{WebUtility.HtmlEncode(r.Spec)}</td><td>{WebUtility.HtmlEncode(r.Value)}</td><td>{WebUtility.HtmlEncode(r.Unit)}</td><td class='{WebUtility.HtmlEncode(r.Result)}'>{WebUtility.HtmlEncode(r.Result)}</td>");
            sb.Append("</tr>");
        }
        sb.Append("</table>");
        return CsvReportGenerator.AtomicWriteAsync(filePath, sb.ToString(), ct);
    }
}

public sealed class Reports(string folder, params IReportGenerator[] generators) : IResultSink
{
    readonly IReportGenerator[] gens = generators.Length > 0 ? generators : [new CsvReportGenerator(), new HtmlReportGenerator()];
    readonly List<ReportRow> panelRows = [];
    DateTimeOffset? startTime;
    string finalSerial = "";

    public static string SafeFilePart(string raw)
    {
        var sb = new StringBuilder();
        foreach (var ch in raw)
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_') sb.Append(ch);
            else sb.Append('_');
            if (sb.Length >= 40) break;
        }
        var res = sb.ToString().Trim('_');
        return string.IsNullOrEmpty(res) ? "UUT" : res;
    }

    public async ValueTask PublishAsync(TestEvent e)
    {
        startTime ??= e.Time;
        if (!string.IsNullOrWhiteSpace(e.Serial)) finalSerial = e.Serial;
        if (e.Section != "Summary")
        {
            if (e.ShowInRunPanel)
            {
                string valText = e.Value.HasValue ? e.Value.Value.ToString("G", CultureInfo.InvariantCulture) : "";
                panelRows.Add(new ReportRow(panelRows.Count + 1, e.Name, e.Spec, valText, e.Unit, e.Status));
            }
            return;
        }

        Directory.CreateDirectory(folder);
        var start = startTime ?? e.Time;
        var passFail = e.Status == "Passed" ? "PASS" : e.Status == "Failed" ? "FAIL" : e.Status.ToUpperInvariant();
        var doc = new ReportDocument(e.RunId, e.Socket, finalSerial, e.Sequence, start, e.Time, e.DurationMs / 1000.0, e.Status, panelRows);
        var baseName = $"{SafeFilePart(finalSerial)}_{e.Time:yyyyMMdd_HHmmssfff}_{e.RunId.ToString("N")[..6]}_{passFail}";
        var basePath = Path.Combine(folder, baseName);
        foreach (var gen in gens)
            await gen.WriteAsync(doc, basePath + gen.Extension);
    }
}
