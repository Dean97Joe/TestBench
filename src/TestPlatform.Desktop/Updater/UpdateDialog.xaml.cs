using System.Diagnostics;
using System.IO;
using System.Windows;

namespace TestPlatform;

public partial class UpdateDialog : Window
{
    readonly UpdateService service;
    UpdateCheckResult? latest;
    CancellationTokenSource? cts;

    public UpdateDialog(UpdateService service)
    {
        this.service = service;
        InitializeComponent();
        CurrentVerText.Text = $"当前版本：v{service.CurrentVersion}";
        LatestVerText.Text = "最新版本：检测中…";
        AutoCheckBox.IsChecked = service.LoadSettings().AutoCheckOnStartup;
        Loaded += async (_, _) => await RunCheckAsync();
        Closed += (_, _) => cts?.Cancel();
    }

    async Task RunCheckAsync()
    {
        cts?.Cancel();
        cts = new CancellationTokenSource();
        BtnRecheck.IsEnabled = BtnUpdate.IsEnabled = BtnOpenWeb.IsEnabled = false;
        StatusText.Text = "正在检查 GitHub Releases…";
        NotesBox.Text = "";
        try
        {
            latest = await service.CheckAsync(cts.Token);
            LatestVerText.Text = $"最新版本：{latest.TagName}";
            NotesBox.Text = string.IsNullOrWhiteSpace(latest.ReleaseNotes) ? "（该版本暂无更新日志）" : latest.ReleaseNotes;
            BtnOpenWeb.IsEnabled = !string.IsNullOrWhiteSpace(latest.HtmlUrl);
            if (latest.HasUpdate)
            {
                StatusText.Text = latest.ZipAssetUrl != null
                    ? $"发现新版本 {latest.TagName}，点击「下载并更新」将自动校验 SHA256 并覆盖重启。"
                    : $"发现新版本 {latest.TagName}，请点击「发布页」手动下载。";
                BtnUpdate.IsEnabled = latest.ZipAssetUrl != null;
            }
            else
            {
                StatusText.Text = "当前已是最新版本。";
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LatestVerText.Text = "最新版本：获取失败";
            StatusText.Text = "检查更新失败：" + ex.Message;
        }
        finally
        {
            BtnRecheck.IsEnabled = true;
        }
    }

    async void Recheck(object sender, RoutedEventArgs e) => await RunCheckAsync();

    void ToggleAutoCheck(object sender, RoutedEventArgs e)
    {
        var s = service.LoadSettings();
        s.AutoCheckOnStartup = AutoCheckBox.IsChecked == true;
        service.SaveSettings(s);
    }

    void OpenReleasePage(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(latest?.HtmlUrl)) return;
        try { Process.Start(new ProcessStartInfo(latest.HtmlUrl) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "打开失败"); }
    }

    async void DownloadAndApply(object sender, RoutedEventArgs e)
    {
        if (latest == null) return;
        cts?.Cancel();
        cts = new CancellationTokenSource();
        BtnRecheck.IsEnabled = BtnUpdate.IsEnabled = false;
        Progress.Visibility = Visibility.Visible;
        Progress.Value = 0;
        StatusText.Text = "正在下载安装包并校验 SHA256…";
        try
        {
            var workDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "TestPlatform", "updates", latest.LatestVersion.ToString());
            var prog = new Progress<double>(p => Progress.Value = p);
            var zipPath = await service.DownloadAndVerifyAsync(latest, workDir, prog, cts.Token);
            StatusText.Text = "SHA256 校验通过，正在准备覆盖更新并重启…";
            var exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "TestPlatform.Desktop.exe");
            var scriptPath = UpdateService.PrepareUpdateScript(zipPath, AppContext.BaseDirectory, exePath, Environment.ProcessId);
            Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            });
            Application.Current.Shutdown();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            StatusText.Text = "更新失败：" + ex.Message;
            BtnRecheck.IsEnabled = BtnUpdate.IsEnabled = true;
        }
    }
}
