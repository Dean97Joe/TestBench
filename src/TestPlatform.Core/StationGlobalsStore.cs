using System.Text.Json;

namespace TestPlatform;

public sealed class StationGlobalsStore
{
    readonly object sync = new();
    readonly string? filePath;
    readonly Dictionary<string, object?> values = [];

    public StationGlobalsStore(string? filePath = null)
    {
        this.filePath = filePath;
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;
        try
        {
            var raw = JsonSerializer.Deserialize<Dictionary<string, object?>>(File.ReadAllText(filePath), SequenceJson.Options);
            if (raw != null)
                foreach (var (k, v) in raw) values[k] = Normalize(v);
        }
        catch
        {
            // Corrupted or unreadable local file falls back to empty store.
        }
    }

    public static object? Normalize(object? value) => value is JsonElement j ? j.ValueKind switch
    {
        JsonValueKind.Number => j.GetDouble(),
        JsonValueKind.String => j.GetString(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null => null,
        JsonValueKind.Array => j.EnumerateArray().Select(x => Normalize(x)).ToArray(),
        _ => throw new InvalidDataException("StationGlobals 不支持嵌套对象")
    } : value;

    public Dictionary<string, object?> Snapshot()
    {
        lock (sync)
        {
            var copy = new Dictionary<string, object?>(values.Count);
            foreach (var (k, v) in values)
                copy[k] = v is object?[] arr ? (object?[])arr.Clone() : v;
            return copy;
        }
    }

    public void Set(string key, object? value)
    {
        if (string.IsNullOrWhiteSpace(key)) throw new InvalidDataException("变量名不能为空");
        lock (sync)
        {
            values[key] = Normalize(value);
            SaveLocked();
        }
    }

    public bool Remove(string key)
    {
        lock (sync)
        {
            if (!values.Remove(key)) return false;
            SaveLocked();
            return true;
        }
    }

    public void ApplyUpdates(IReadOnlyDictionary<string, object?> updated)
    {
        if (updated.Count == 0) return;
        lock (sync)
        {
            bool changed = false;
            foreach (var (k, v) in updated)
            {
                var norm = Normalize(v);
                if (!values.TryGetValue(k, out var existing) || !Equals(existing, norm))
                {
                    values[k] = norm;
                    changed = true;
                }
            }
            if (changed) SaveLocked();
        }
    }

    void SaveLocked()
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(values, SequenceJson.Options));
            File.Move(tmp, filePath, true);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }
}
