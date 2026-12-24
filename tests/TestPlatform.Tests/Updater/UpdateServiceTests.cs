using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace TestPlatform;

public sealed class UpdateServiceTests
{
    sealed class MockHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }

    static byte[] CreateSampleZip()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry("version.txt");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("1.1.0");
        }
        return ms.ToArray();
    }

    [Fact]
    public void VersionParsingAndComparison()
    {
        Assert.Equal(new Version(1, 2, 3), UpdateService.ParseVersion("v1.2.3"));
        Assert.Equal(new Version(1, 2, 0), UpdateService.ParseVersion("V1.2.0-beta.1"));
        Assert.True(UpdateService.ParseVersion("v1.1.0") > UpdateService.ParseVersion("1.0.0"));
        Assert.False(UpdateService.ParseVersion("v1.0.0") > UpdateService.ParseVersion("1.0.0"));
        Assert.False(UpdateService.ParseVersion("v0.9.9") > UpdateService.ParseVersion("1.0.0"));
    }

    [Fact]
    public async Task CheckAndDownloadWithValidSha256Succeeds()
    {
        var zipBytes = CreateSampleZip();
        var sha = Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();
        var dir = Path.Combine(Path.GetTempPath(), $"tp_upd_{Guid.NewGuid():N}");
        var cfg = Path.Combine(dir, "update.json");

        var handler = new MockHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            if (url.EndsWith("/releases/latest"))
            {
                const string json = """
                    {
                      "tag_name": "v1.1.0",
                      "body": "Release notes for 1.1.0",
                      "html_url": "https://github.com/Dean97Joe/TestBench/releases/tag/v1.1.0",
                      "assets": [
                        { "name": "TestPlatform-win-x64-v1.1.0.zip", "browser_download_url": "https://example.local/TestPlatform-win-x64-v1.1.0.zip" },
                        { "name": "SHA256SUMS.txt", "browser_download_url": "https://example.local/SHA256SUMS.txt" }
                      ]
                    }
                    """;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            }
            if (url.EndsWith(".zip"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) };
            if (url.EndsWith("SHA256SUMS.txt"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{sha}  TestPlatform-win-x64-v1.1.0.zip\n") };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        try
        {
            using var svc = new UpdateService(cfg, handler, new Version(1, 0, 0));
            var res = await svc.CheckAsync();
            Assert.True(res.HasUpdate);
            Assert.Equal("v1.1.0", res.TagName);
            Assert.Equal("TestPlatform-win-x64-v1.1.0.zip", res.ZipAssetName);

            var zipPath = await svc.DownloadAndVerifyAsync(res, Path.Combine(dir, "dl"));
            Assert.True(File.Exists(zipPath));

            var scriptPath = UpdateService.PrepareUpdateScript(zipPath, Path.Combine(dir, "install"), Path.Combine(dir, "install", "TestPlatform.Desktop.exe"), 999999);
            Assert.True(File.Exists(scriptPath));
            Assert.True(File.Exists(Path.Combine(dir, "dl", "staging", "version.txt")));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task DownloadWithTamperedSha256ThrowsAndDeletesFile()
    {
        var zipBytes = CreateSampleZip();
        var dir = Path.Combine(Path.GetTempPath(), $"tp_badsha_{Guid.NewGuid():N}");
        var handler = new MockHandler(req =>
        {
            if (req.RequestUri!.ToString().EndsWith(".zip"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new string('0', 64) + "  pkg.zip") };
        });
        try
        {
            using var svc = new UpdateService(Path.Combine(dir, "u.json"), handler, new Version(1, 0, 0));
            var info = new UpdateCheckResult(new(1, 0, 0), new(1, 1, 0), true, "v1.1.0", "", "https://example.local", "https://example.local/pkg.zip", "pkg.zip", "https://example.local/SHA256SUMS.txt");
            await Assert.ThrowsAsync<InvalidDataException>(() => svc.DownloadAndVerifyAsync(info, Path.Combine(dir, "dl")));
            Assert.False(File.Exists(Path.Combine(dir, "dl", "pkg.zip")));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void SettingsPersistenceRoundTrip()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"tp_uset_{Guid.NewGuid():N}");
        var path = Path.Combine(dir, "update.json");
        try
        {
            using var svc = new UpdateService(path, currentVersionOverride: new Version(1, 0, 0));
            var def = svc.LoadSettings();
            Assert.True(def.AutoCheckOnStartup);
            Assert.Equal("Dean97Joe/TestBench", def.Repo);

            svc.SaveSettings(new UpdateSettings { AutoCheckOnStartup = false, Repo = "Dean97Joe/TestBench" });
            var reloaded = svc.LoadSettings();
            Assert.False(reloaded.AutoCheckOnStartup);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
