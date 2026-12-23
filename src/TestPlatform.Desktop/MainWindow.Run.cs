using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TestPlatform;

public partial class MainWindow
{
    readonly Dictionary<int, CancellationTokenSource> active = [];
    readonly string reports = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TestPlatform", "reports");
    int total, passed;

    string[]? PromptSerials(int count, string entry)
    {
        var body = new StackPanel { Margin = new(20) };
        var dialog = new Window
        {
            Title = "运行序列 · 离线模拟", Width = 410, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this, Content = body,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, FontFamily = FontFamily, FontSize = FontSize
        };
        body.Children.Add(new TextBlock { Text = Current!.Caption + "  /  " + entry, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        var inputs = new List<TextBox>();
        for (var i = 0; i < count; i++)
        {
            body.Children.Add(new TextBlock { Text = $"工位 {i + 1:00}   /   SN", Margin = new(0,12,0,4) });
            var input = new TextBox { Text = $"DEMO-{i + 1:00}", Padding = new(6) };
            input.GotKeyboardFocus += (_, _) => input.SelectAll();
            inputs.Add(input);
            body.Children.Add(input);
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0,20,0,0) };
        var run = new Button { Content = "开始运行", IsDefault = true, Padding = new(16,5,16,5) };
        buttons.Children.Add(run);
        buttons.Children.Add(new Button { Content = "取消", IsCancel = true, Padding = new(16,5,16,5), Margin = new(8,0,0,0) });
        body.Children.Add(buttons);
        run.Click += (_, _) =>
        {
            var missing = inputs.Find(t => string.IsNullOrWhiteSpace(t.Text));
            if (missing == null) dialog.DialogResult = true;
            else { missing.Focus(); missing.BorderBrush = Brushes.Firebrick; }
        };
        dialog.Loaded += (_, _) => inputs[0].Focus();
        dialog.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || Keyboard.FocusedElement is not TextBox t || t == inputs[^1]) return;
            e.Handled = true;
            inputs[inputs.IndexOf(t) + 1].Focus();
        };
        return dialog.ShowDialog() == true ? inputs.Select(t => t.Text.Trim()).ToArray() : null;
    }

    void Run(object sender, RoutedEventArgs e) => RunSequence(null);

    void RunSequence(string? startAt)
    {
        if (Current is not { } editor || !Shell.IsVisible) return;
        string json = editor.Draft.Text;
        try
        {
            station.Check(json, startAt: startAt);
            startAt ??= SequenceJson.Parse(json).EntryName;
        }
        catch (Exception ex)
        {
            editor.Notify(editor.Analysis.Text = ex.Message);
            ShowProperties(1);
            return;
        }
        var serials = PromptSerials(StationCount.SelectedIndex + 1, startAt);
        if (serials != null) StartSession(json, serials, startAt);
    }

    void StartSession(string json, string[] serials, string entry)
    {
        SetFloatingVisible(false);
        Shell.Visibility = Visibility.Collapsed;
        Testing.Visibility = Visibility.Visible;
        CountLabel.Text = $"工位数  {serials.Length}";
        RunTitle.Text = Current!.Caption + "    /    " + entry;
        Title = "TestPlatform  ·  测试执行";
        Stations.Children.Clear();
        Stations.Columns = serials.Length == 1 ? 1 : 2;
        for (int i = 0; i < serials.Length; i++)
        {
            int socket = i;
            var view = new StationView(i, serials[i]);
            Stations.Children.Add(view);
            view.Stop.Click += (_, _) => { if (active.TryGetValue(socket, out var c)) c.Cancel(); };
            view.Start.Click += async (_, _) => await RunSocket(socket, view, json, entry);
            view.Serial.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter && view.Start.IsEnabled)
                {
                    e.Handled = true;
                    view.Start.RaiseEvent(new(Button.ClickEvent));
                }
            };
            _ = RunSocket(socket, view, json, entry);
        }
    }

    void Stats()
    {
        StopBoth.IsEnabled = active.Count > 0;
        Back.IsEnabled = active.Count == 0;
        Yield.Text = $"通过 {passed}   /   完成 {total}      良率 {(total == 0 ? "—" : ((double)passed / total).ToString("P1"))}";
    }

    async Task RunSocket(int socket, StationView view, string json, string entry)
    {
        if (active.ContainsKey(socket)) return;
        var serial = view.Serial.Text.Trim();
        if (serial.Length == 0) { Info.Text = "请先输入 SN"; return; }
        using var c = new CancellationTokenSource();
        active.Add(socket, c);
        Stats();
        view.SetState("运行中", Brushes.SteelBlue, true);
        Info.Text = "正在执行 " + RunTitle.Text;
        try
        {
            var progress = new Progress<TestEvent>(view.Append);
            var result = await Task.Run(() => station.StartAsync(json, socket, serial, reports, c.Token, progress, startAt: entry));
            total++;
            if (result == StepStatus.Passed) passed++;
            var label = result switch { StepStatus.Passed => "PASS", StepStatus.Failed => "FAIL", StepStatus.Terminated => "已中止", _ => "ERROR" };
            view.SetState(label, result == StepStatus.Passed ? Brushes.SeaGreen : Brushes.Firebrick, false);
            Info.Text = "报告目录  " + reports;
        }
        catch (Exception ex)
        {
            view.SetState("ERROR", Brushes.Firebrick, false);
            Info.Text = ex.GetBaseException().Message;
        }
        finally
        {
            active.Remove(socket);
            Stats();
            view.Serial.SelectAll();
        }
    }

    void ReturnToEditor(object sender, RoutedEventArgs e)
    {
        if (active.Count != 0) return;
        Testing.Visibility = Visibility.Collapsed;
        Shell.Visibility = Visibility.Visible;
        SetFloatingVisible(true);
        RefreshStatus(Current!);
    }

    void StopAll(object sender, RoutedEventArgs e)
    {
        foreach (var c in active.Values.ToArray()) c.Cancel();
    }

    void ViewReports(object sender, RoutedEventArgs e)
    {
        try { Directory.CreateDirectory(reports); Process.Start(new ProcessStartInfo(reports) { UseShellExecute = true }); }
        catch (Exception ex) { Info.Text = ex.Message; }
    }
}
