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
    DebugController? activeDebug;
    record WatchEntry(string Key, string Value);

    void ProcessModelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (StationCount == null || ProcessModel == null) return;
        if (ProcessModel.SelectedIndex == 0) // Sequential
        {
            StationCount.SelectedIndex = 0;
            StationCount.IsEnabled = false;
        }
        else if (ProcessModel.SelectedIndex == 2) // Batch
        {
            StationCount.IsEnabled = true;
            if (StationCount.SelectedIndex == 0) StationCount.SelectedIndex = 1;
        }
        else // Parallel
        {
            StationCount.IsEnabled = true;
        }
    }

    void DebugPause(object sender, RoutedEventArgs e) => activeDebug?.Pause();
    void DebugContinue(object sender, RoutedEventArgs e) => activeDebug?.Continue();
    void DebugStepOver(object sender, RoutedEventArgs e) => activeDebug?.StepOver();
    void DebugStepInto(object sender, RoutedEventArgs e) => activeDebug?.StepInto();
    void DebugStepOut(object sender, RoutedEventArgs e) => activeDebug?.StepOut();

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
        bool isBatch = ProcessModel.SelectedIndex == 2;
        try
        {
            station.Check(json, batch: isBatch, startAt: startAt);
            startAt ??= SequenceJson.Parse(json).EntryName;
        }
        catch (Exception ex)
        {
            editor.Notify(editor.Analysis.Text = ex.Message);
            ShowProperties(1);
            return;
        }
        int count = ProcessModel.SelectedIndex == 0 ? 1
            : isBatch ? Math.Max(2, StationCount.SelectedIndex + 1)
            : StationCount.SelectedIndex + 1;
        var serials = PromptSerials(count, startAt);
        if (serials != null) StartSession(json, serials, startAt, isBatch);
    }

    void StartSession(string json, string[] serials, string entry, bool isBatch)
    {
        SetFloatingVisible(false);
        Shell.Visibility = Visibility.Collapsed;
        Testing.Visibility = Visibility.Visible;
        var modelName = ProcessModel.SelectedIndex switch { 0 => "Sequential", 2 => "Batch", _ => "Parallel" };
        CountLabel.Text = $"{modelName} · 工位数 {serials.Length}";
        RunTitle.Text = $"{Current!.Caption}  /  {entry}  ({modelName})";
        Title = "TestPlatform  ·  测试执行";
        Stations.Children.Clear();
        Stations.Columns = serials.Length == 1 ? 1 : 2;

        RendezvousManager? batchMgr = isBatch ? new RendezvousManager(serials.Length) : null;
        activeDebug = serials.Length == 1 ? new DebugController() : null;
        DebugBar.Visibility = activeDebug != null ? Visibility.Visible : Visibility.Collapsed;
        WatchPane.Visibility = Visibility.Collapsed;
        DebugLocation.Text = "";
        if (activeDebug != null)
        {
            foreach (var bp in Current.Breakpoints) activeDebug.Breakpoints.Add(bp);
            activeDebug.Paused += info => Dispatcher.InvokeAsync(() =>
            {
                DebugLocation.Text = $"停驻: {info.Sequence}/{info.Section}/{info.StepName}";
                BtnContinue.IsEnabled = BtnStepOver.IsEnabled = BtnStepInto.IsEnabled = BtnStepOut.IsEnabled = true;
                BtnPause.IsEnabled = false;
                WatchList.ItemsSource = info.Variables
                    .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                    .Select(kv => new WatchEntry(kv.Key, System.Text.Json.JsonSerializer.Serialize(kv.Value, SequenceJson.Options)))
                    .ToList();
                WatchPane.Visibility = Visibility.Visible;
            });
            activeDebug.Resumed += () => Dispatcher.InvokeAsync(() =>
            {
                DebugLocation.Text = "";
                BtnContinue.IsEnabled = BtnStepOver.IsEnabled = BtnStepInto.IsEnabled = BtnStepOut.IsEnabled = false;
                BtnPause.IsEnabled = active.Count > 0;
            });
        }

        for (int i = 0; i < serials.Length; i++)
        {
            int socket = i;
            var view = new StationView(i, serials[i]);
            Stations.Children.Add(view);
            view.Stop.Click += (_, _) => { if (active.TryGetValue(socket, out var c)) c.Cancel(); };
            view.Start.Click += async (_, _) => await RunSocket(socket, view, json, entry, isBatch ? new RendezvousManager(1) : null, activeDebug);
            _ = RunSocket(socket, view, json, entry, batchMgr, activeDebug);
        }
    }

    void Stats()
    {
        StopBoth.IsEnabled = active.Count > 0;
        Back.IsEnabled = active.Count == 0;
        if (activeDebug != null && active.Count == 0)
        {
            BtnPause.IsEnabled = BtnContinue.IsEnabled = BtnStepOver.IsEnabled = BtnStepInto.IsEnabled = BtnStepOut.IsEnabled = false;
        }
        Yield.Text = $"通过 {passed}   /   完成 {total}      良率 {(total == 0 ? "—" : ((double)passed / total).ToString("P1"))}";
    }

    static int EstimateVisibleSteps(string json, string entry)
    {
        try
        {
            var file = SequenceJson.Parse(json);
            var map = file.Sequences.ToDictionary(s => s.Name);
            HashSet<string> seen = [];
            int Count(string name)
            {
                if (!seen.Add(name) || !map.TryGetValue(name, out var seq)) return 0;
                int total = 0;
                foreach (var s in seq.Setup.Concat(seq.Main).Concat(seq.Cleanup).Where(x => x.Enabled && x.RunMode != StepRunMode.Skip))
                {
                    if (s.EffectiveShowInRunPanel()) total++;
                    if (s.Type == StepType.SequenceCall && !string.IsNullOrEmpty(s.Target)) total += Count(s.Target);
                }
                seen.Remove(name);
                return total;
            }
            return Math.Max(1, Count(entry));
        }
        catch { return 1; }
    }

    async Task RunSocket(int socket, StationView view, string json, string entry, RendezvousManager? batchMgr, DebugController? debug)
    {
        if (active.ContainsKey(socket)) return;
        var serial = view.Serial.Text.Trim();
        if (serial.Length == 0) { Info.Text = "请先输入 SN"; return; }
        using var c = new CancellationTokenSource();
        active.Add(socket, c);
        Stats();
        view.BeginRun(serial, EstimateVisibleSteps(json, entry));
        Info.Text = "正在执行 " + RunTitle.Text;
        try
        {
            var progress = new Progress<TestEvent>(view.Append);
            var result = await Task.Run(() => station.StartAsync(json, socket, serial, reports, c.Token, progress, batchMgr, debug, startAt: entry, popupHandler: ShowMessagePopupAsync));
            total++;
            if (result == StepStatus.Passed) passed++;
            view.FinishRun(result);
            Info.Text = "报告目录  " + reports;
        }
        catch (Exception ex)
        {
            view.FinishRun(StepStatus.Error);
            Info.Text = ex.GetBaseException().Message;
        }
        finally
        {
            active.Remove(socket);
            Stats();
        }
    }

    Task<int> ShowMessagePopupAsync(string title, string message, string[] buttons, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.InvokeAsync(() =>
        {
            if (ct.IsCancellationRequested) { tcs.TrySetCanceled(ct); return; }
            var body = new StackPanel { Margin = new(20) };
            body.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 380, Margin = new(0, 0, 0, 18) });
            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var dialog = new Window
            {
                Title = title, SizeToContent = SizeToContent.WidthAndHeight, MinWidth = 320,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this, Content = body,
                ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, FontFamily = FontFamily, FontSize = FontSize
            };
            int result = 1;
            for (int i = 0; i < buttons.Length; i++)
            {
                int idx = i + 1;
                var b = new Button { Content = buttons[i], Padding = new(16, 5, 16, 5), Margin = new(8, 0, 0, 0), IsDefault = i == 0 };
                b.Click += (_, _) => { result = idx; dialog.DialogResult = true; };
                btnRow.Children.Add(b);
            }
            body.Children.Add(btnRow);
            using var reg = ct.Register(() => Dispatcher.InvokeAsync(() => { try { dialog.Close(); } catch { } }));
            dialog.ShowDialog();
            if (ct.IsCancellationRequested) tcs.TrySetCanceled(ct);
            else tcs.TrySetResult(result);
        });
        return tcs.Task;
    }

    void ReturnToEditor(object sender, RoutedEventArgs e)
    {
        if (active.Count != 0) return;
        activeDebug = null;
        WatchPane.Visibility = Visibility.Collapsed;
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
