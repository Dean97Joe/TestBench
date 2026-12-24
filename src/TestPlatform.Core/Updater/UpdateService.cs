using System.IO.Compression;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TestPlatform;

public sealed class UpdateSettings
{
    public bool AutoCheckOnStartup { get; set; } = true;
    public string Repo { get; set; } = "Dean97Joe/TestBench";
}

public sealed record UpdateCheckResult(
    Version CurrentVersion,
    Version LatestVersion,
    bool HasUpdate,
    string TagName,
    string ReleaseNotes,
    string HtmlUrl,
    string? ZipAssetUrl,
    string? ZipAssetName,
    string? Sha256AssetUrl);

public sealed class UpdateService : IDisposable
{
    readonly string settingsPath;
    readonly HttpClient http;
    readonly Version currentVersion;

    public Version CurrentVersion => currentVersion;

    public UpdateService(string? settingsPath = null, HttpMessageHandler? handler = null, Version? currentVersionOverride = null)
    {
        this.settingsPath = settingsPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TestPlatform", "update.json");
        var rawVer = currentVersionOverride ?? Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(1, 0, 0);
        currentVersion = new Version(Math.Max(0, rawVer.Major), Math.Max(0, rawVer.Minor), Math.Max(0, rawVer.Build));
        http = handler != null ? new HttpClient(handler, disposeHandler: false) : new HttpClient();
        http.Timeout = TimeSpan.FromSeconds(30);
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("TestPlatform-Updater", currentVersion.ToString()));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        var token = Environment.GetEnvironmentVariable("TESTPLATFORM_GITHUB_TOKEN");
        if (!string.IsNullOrWhiteSpace(token))
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
    }

    public UpdateSettings LoadSettings()
    {
        if (!File.Exists(settingsPath)) return new UpdateSettings();
        try
        {
            return JsonSerializer.Deserialize<UpdateSettings>(File.ReadAllText(settingsPath), SequenceJson.Options) ?? new UpdateSettings();
        }
        catch
        {
            return new UpdateSettings();
        }
    }

    public void SaveSettings(UpdateSettings settings)
    {
        var dir = Path.GetDirectoryName(settingsPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = settingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(settings, SequenceJson.Options), Encoding.UTF8);
            File.Move(tmp, settingsPath, true);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    public static Version ParseVersion(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return new Version(0, 0, 0);
        var s = tag.Trim();
        if (s.StartsWith('v') || s.StartsWith('V')) s = s[1..];
        int dash = s.IndexOf('-');
        if (dash >= 0) s = s[..dash];
        var parts = s.Split('.', StringSplitOptions.RemoveEmptyEntries);
        int major = parts.Length > 0 && int.TryParse(parts[0], out var m) ? m : 0;
        int minor = parts.Length > 1 && int.TryParse(parts[1], out var n) ? n : 0;
        int patch = parts.Length > 2 && int.TryParse(parts[2], out var p) ? p : 0;
        return new Version(major, minor, patch);
    }

    public async Task<UpdateCheckResult> CheckAsync(CancellationToken ct = default)
    {
        var settings = LoadSettings();
        var repo = string.IsNullOrWhiteSpace(settings.Repo) ? "Dean97Joe/TestBench" : settings.Repo.Trim();
        var url = $"https://api.github.com/repos/{repo}/releases/latest";
        using var resp = await http.GetAsync(url, ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            throw new InvalidOperationException($"仓库 {repo} 尚未发布任何 Release");
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
        var body = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
        var htmlUrl = root.TryGetProperty("html_url", out var h) ? h.GetString() ?? $"https://github.com/{repo}/releases" : $"https://github.com/{repo}/releases";

        string? zipUrl = null, zipName = null, shaUrl = null;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                var dl = asset.TryGetProperty("browser_download_url", out var d) ? d.GetString() : null;
                if (string.IsNullOrEmpty(dl)) continue;
                if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && zipUrl == null)
                {
                    zipUrl = dl;
                    zipName = name;
                }
                else if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase))
                {
                    shaUrl = dl;
                }
            }
        }

        var latest = ParseVersion(tag);
        return new UpdateCheckResult(currentVersion, latest, latest > currentVersion, tag, body, htmlUrl, zipUrl, zipName, shaUrl);
    }

    public static string? ParseExpectedSha256(string checksumText, string? zipFileName)
    {
        if (string.IsNullOrWhiteSpace(checksumText)) return null;
        var lines = checksumText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var line in lines)
        {
            var tokens = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 1 && tokens[0].Length == 64)
                return tokens[0].ToLowerInvariant();
            if (tokens.Length >= 2 && tokens[0].Length == 64)
            {
                var file = tokens[^1].TrimStart('*');
                if (zipFileName == null || string.Equals(Path.GetFileName(file), Path.GetFileName(zipFileName), StringComparison.OrdinalIgnoreCase))
                    return tokens[0].ToLowerInvariant();
            }
        }
        return null;
    }

    public static async Task<string> ComputeSha256Async(string filePath, CancellationToken ct = default)
    {
        await using var fs = File.OpenRead(filePath);
        using var sha = SHA256.Create();
        var hash = await sha.ComputeHashAsync(fs, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public async Task<string> DownloadAndVerifyAsync(UpdateCheckResult info, string workDir, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(info.ZipAssetUrl))
            throw new InvalidOperationException("当前 Release 未包含 .zip 安装包资产");

        Directory.CreateDirectory(workDir);
        var fileName = Path.GetFileName(info.ZipAssetName ?? $"TestPlatform-{info.LatestVersion}.zip");
        var zipPath = Path.Combine(workDir, fileName);

        using (var resp = await http.GetAsync(info.ZipAssetUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            long? total = resp.Content.Headers.ContentLength;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(zipPath);
            var buf = new byte[81920];
            long readTotal = 0;
            int n;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                readTotal += n;
                if (total > 0) progress?.Report(Math.Min(95.0, readTotal * 95.0 / total.Value));
            }
        }

        if (!string.IsNullOrWhiteSpace(info.Sha256AssetUrl))
        {
            var checksumText = await http.GetStringAsync(info.Sha256AssetUrl, ct);
            var expected = ParseExpectedSha256(checksumText, fileName);
            if (string.IsNullOrEmpty(expected))
            {
                File.Delete(zipPath);
                throw new InvalidDataException("无法解析 Release 中的 SHA256 校验值");
            }
            var actual = await ComputeSha256Async(zipPath, ct);
            if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(zipPath);
                throw new InvalidDataException($"安装包 SHA256 校验失败，已中止更新 (期望 {expected[..12]}..., 实际 {actual[..12]}...)");
            }
        }

        progress?.Report(100.0);
        return zipPath;
    }

    public static string PrepareUpdateScript(string verifiedZipPath, string installDir, string exePath, int currentPid)
    {
        var workDir = Path.GetDirectoryName(verifiedZipPath)!;
        var stagingDir = Path.Combine(workDir, "staging");
        if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, true);
        ZipFile.ExtractToDirectory(verifiedZipPath, stagingDir, true);

        var scriptPath = Path.Combine(workDir, "apply_update.ps1");
        string Esc(string p) => p.Replace("'", "''");
        var script = $$"""
            $ErrorActionPreference = 'Stop'
            $pidToWait = {{currentPid}}
            $staging = '{{Esc(stagingDir)}}'
            $target = '{{Esc(installDir.TrimEnd('\\', '/'))}}'
            $exe = '{{Esc(exePath)}}'
            for ($i = 0; $i -lt 60; $i++) {
                if (-not (Get-Process -Id $pidToWait -ErrorAction SilentlyContinue)) { break }
                Start-Sleep -Milliseconds 500
            }
            Copy-Item -Path (Join-Path $staging '*') -Destination $target -Recurse -Force
            if (Test-Path $exe) { Start-Process -FilePath $exe }
            Remove-Item -Path $staging -Recurse -Force -ErrorAction SilentlyContinue
            """;
        File.WriteAllText(scriptPath, script, new UTF8Encoding(true));
        return scriptPath;
    }

    public void Dispose() => http.Dispose();
}
