using System.Text.Json;
using System.Text.RegularExpressions;
using System.Globalization;
using System.Collections.Concurrent;
namespace TestPlatform;

public sealed class Variables : Dictionary<string, object?>
{
    public static object? ConvertValue(object? value) => value is JsonElement j ? j.ValueKind switch
    {
        JsonValueKind.Number => j.GetDouble(),
        JsonValueKind.String => j.GetString(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null => null,
        JsonValueKind.Array => j.EnumerateArray().Select(x => ConvertValue(x)).ToArray(),
        _ => throw new InvalidDataException("不支持嵌套对象")
    } : value;
    public void Import(string prefix, Dictionary<string, object?> source)
    {
        foreach (var (k, v) in source) Add(prefix + "." + k, ConvertValue(v));
    }
    public object? Read(string key) => TryGetValue(key, out var v) ? v : throw new InvalidDataException("未声明变量 " + key);
    public void Set(string key, object? value)
    {
        if (key.StartsWith("RunState.") || key.StartsWith("Step.")) throw new InvalidDataException("只读 " + key);
        if (Read(key) is object old && old.GetType() != value?.GetType()) throw new InvalidDataException("类型不匹配 " + key);
        this[key] = value;
    }
}

public interface IExpressionEngine
{
    object? Evaluate(string text, Variables vars);
    void ExecuteStatements(string? text, Variables vars);
}
public sealed class Expressions : IExpressionEngine
{
    delegate object? Eval(Variables v);
    readonly ConcurrentDictionary<(bool, string), Eval> cache = new();
    public object? Evaluate(string text, Variables vars) => cache.GetOrAdd((false, text), t => new Parser(t.Item2).Compile(false))(vars);
    public void ExecuteStatements(string? text, Variables vars)
    {
        if (!string.IsNullOrWhiteSpace(text)) cache.GetOrAdd((true, text), t => new Parser(t.Item2).Compile(true))(vars);
    }
    public static double Number(object? x) => x is double d && double.IsFinite(d) ? d : throw new InvalidDataException("需要有效数字");
    public static bool Bool(object? x) => x is bool b ? b : throw new InvalidDataException("需要布尔值");
    public void Check(StepDefinition step, SequenceDefinition seq, SequenceFile file, bool standalone = false, IReadOnlyDictionary<string, object?>? stationGlobals = null)
    {
        void Symbol(string key, bool write)
        {
            if (key.StartsWith("Parameters.") && seq.Name != file.EntryName && !standalone) return;
            if (key.StartsWith("Locals.") && seq.Locals.ContainsKey(key[7..])) return;
            if (key.StartsWith("FileGlobals.") && file.FileGlobals.ContainsKey(key[12..])) return;
            if (key.StartsWith("StationGlobals.") && stationGlobals != null && stationGlobals.ContainsKey(key[15..])) return;
            if (!write && key is "Step.Result.Numeric" or "Step.Result.Status" or "Step.Limits.Low" or "Step.Limits.High" or "RunState.SocketIndex" or "RunState.UutSerialNumber") return;
            throw new InvalidDataException(step.Name + " 未声明或只读 " + key);
        }
        foreach (var key in step.OutputMappings.Values) Symbol(key, true);
        foreach (var t in new[] { step.Precondition, step.StatusExpression })
            if (t != null) new Parser(t, Symbol).Compile(false);
        foreach (var t in new[] { step.PreExpression, step.PostExpression })
            if (t != null) new Parser(t, Symbol).Compile(true);
        foreach (var input in step.Inputs.Values)
            if (Variables.ConvertValue(input) is string s && s.StartsWith("${") && s.EndsWith('}'))
                new Parser(s[2..^1], Symbol).Compile(false);
        if (step.Flow is { } f)
        {
            if (f.Condition != null && !(f.Kind == FlowKind.Case && f.IsDefault == true))
                new Parser(f.Condition, Symbol).Compile(false);
            foreach (var exprText in new[] { f.StartExpression, f.StopExpression, f.StepExpression, f.CollectionExpression })
                if (exprText != null) new Parser(exprText, Symbol).Compile(false);
            foreach (var stmtText in new[] { f.InitExpression, f.IncrementExpression })
                if (stmtText != null) new Parser(stmtText, Symbol).Compile(true);
            foreach (var varName in new[] { f.ItemVariable, f.IndexVariable, f.Variable })
                if (!string.IsNullOrWhiteSpace(varName)) Symbol(varName, true);
        }
    }
    sealed class Parser
    {
        static readonly Regex token = new("""\G\s*([A-Za-z_]\w*(?:\.\w+)*|\d+(?:\.\d+)?|"(?:\\.|[^"\\])*"|==|!=|>=|<=|\+=|-=|&&|\|\||[=><+*/!,();-])""", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
        readonly string source;
        int pos;
        string current = "";
        readonly Action<string, bool>? check;
        public Parser(string text, Action<string, bool>? check = null)
        {
            this.check = check; source = text.Trim();
            if (source.Length > 2048) throw new InvalidDataException("表达式过长");
            Next();
        }
        Exception Error() => new InvalidDataException($"表达式位置 {pos - current.Length + 1} 附近 {current}");
        string Next()
        {
            var last = current;
            if (pos == source.Length) current = "";
            else
            {
                var m = token.Match(source, pos);
                if (!m.Success) throw new InvalidDataException("非法字符位置 " + (pos + 1));
                current = m.Groups[1].Value; pos += m.Length;
            }
            return last;
        }
        bool Take(string s) { if (current != s) return false; Next(); return true; }
        void Expect(string s) { if (!Take(s)) throw Error(); }
        public Eval Compile(bool statements)
        {
            if (!statements) { var expr = Parse(); Expect(""); return expr; }
            List<Action<Variables>> list = [];
            do
            {
                var name = Next(); check?.Invoke(name, true); var op = Next();
                if (op is not ("=" or "+=" or "-=")) throw Error();
                var rhs = Parse();
                list.Add(v => v.Set(name, op == "=" ? rhs(v) : Apply(op[..1], v.Read(name), rhs(v))));
            } while (Take(";") && current != "");
            Expect("");
            return v => { foreach (var action in list) action(v); return null; };
        }
        static int Level(string op) => op switch { "||" => 1, "&&" => 2, "==" or "!=" => 3, ">" or "<" or ">=" or "<=" => 4, "+" or "-" => 5, "*" or "/" => 6, _ => 0 };
        Eval Parse(int min = 1, int depth = 0)
        {
            if (depth > 64) throw Error();
            Eval left;
            string s = Next();
            if (s == "(") { left = Parse(1, depth + 1); Expect(")"); }
            else if (s is "-" or "!") { var f = Parse(7, depth + 1); left = v => s == "-" ? -Number(f(v)) : !Bool(f(v)); }
            else if (s.StartsWith('"')) { var str = JsonSerializer.Deserialize<string>(s); left = _ => str; }
            else if (double.TryParse(s, CultureInfo.InvariantCulture, out var num)) left = _ => num;
            else if (s is "true" or "false") left = _ => s == "true";
            else if (Take("("))
            {
                if (s is not ("Format" or "Abs" or "Min" or "Max" or "Round" or "Sqrt" or "Pow" or "Len" or "Trim" or "Iif")) throw new InvalidDataException("不允许调用 " + s);
                List<Eval> args = [];
                if (!Take(")")) { do args.Add(Parse(1, depth + 1)); while (Take(",")); Expect(")"); }
                left = v => Call(s, args.Select(a => a(v)).ToArray());
            }
            else if (s.Length > 0 && char.IsLetter(s[0])) { check?.Invoke(s, false); left = v => v.Read(s); }
            else throw Error();
            while (Level(current) >= min)
            {
                var op = Next(); var a = left; var b = Parse(Level(op) + 1, depth + 1);
                left = v => op switch { "&&" => Bool(a(v)) && Bool(b(v)), "||" => Bool(a(v)) || Bool(b(v)), _ => Apply(op, a(v), b(v)) };
            }
            return left;
        }
        static object Apply(string op, object? a, object? b) => op switch
        {
            "==" => Equals(a, b),
            "!=" => !Equals(a, b),
            "+" when a is string || b is string => $"{a}{b}",
            "+" => Number(a) + Number(b),
            "-" => Number(a) - Number(b),
            "*" => Number(a) * Number(b),
            "/" => Number(b) != 0 ? Number(a) / Number(b) : throw new DivideByZeroException(),
            ">" => Number(a) > Number(b),
            "<" => Number(a) < Number(b),
            ">=" => Number(a) >= Number(b),
            "<=" => Number(a) <= Number(b),
            _ => throw new InvalidDataException(op)
        };
        static object? Call(string name, object?[] a) => (name, a.Length) switch
        {
            ("Format", > 0) => string.Format(CultureInfo.InvariantCulture, (string)a[0]!, a[1..]),
            ("Min", 2) => Math.Min(Number(a[0]), Number(a[1])),
            ("Max", 2) => Math.Max(Number(a[0]), Number(a[1])),
            ("Pow", 2) => Math.Pow(Number(a[0]), Number(a[1])),
            ("Abs", 1) => Math.Abs(Number(a[0])),
            ("Round", 2) => Math.Round(Number(a[0]), (int)Number(a[1])),
            ("Sqrt", 1) => Math.Sqrt(Number(a[0])),
            ("Trim", 1) => ((string)a[0]!).Trim(),
            ("Len", 1) => a[0] is Array arr ? (double)arr.Length : (double)((string)a[0]!).Length,
            ("Iif", 3) => Bool(a[0]) ? a[1] : a[2],
            _ => throw new InvalidDataException(name + " 参数错误")
        };
    }
}

