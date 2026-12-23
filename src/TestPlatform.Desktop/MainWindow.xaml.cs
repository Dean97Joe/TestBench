using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using System.IO;
using System.Diagnostics;
namespace TestPlatform;

public partial class MainWindow : Window
{
    readonly Station station = new();
    readonly Dictionary<int, CancellationTokenSource> active = [];
    readonly string reports = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TestPlatform", "reports");
    int total, passed;
    string saved = "";
    bool Discard() => Draft.Text == saved || MessageBox.Show("放弃未保存的序列修改？", "序列草稿", MessageBoxButton.YesNo) == MessageBoxResult.Yes;
    public MainWindow()
    {
        InitializeComponent();
        Modules.ItemsSource = station.Plugins.Keys;
        Draft.Text = File.ReadAllText(SequenceJson.Sample); saved = Draft.Text;
        Draft.TextChanged += (_, _) => { Tree.Items.Clear(); Info.Text = "草稿已修改，请重新检查"; };
        Preview();
        for (int i = 0; i < 2; i++) AddSocket(i);
        Stats();
        Closing += (_, e) =>
        {
            if (active.Count > 0) { e.Cancel = true; StopAll(this, new()); Info.Text = "正在清理，完成后请再次关闭"; return; }
            e.Cancel = !Discard();
        };
        Closed += (_, _) => station.Dispose();
    }
    void Stats() => Yield.Text = $"通过 {passed}   /   完成 {total}      良率 {(total == 0 ? "—" : ((double)passed / total).ToString("P1"))}";
    void AddSocket(int i)
    {
        var body = new StackPanel();
        Cards.Children.Add(new Border { Background = Brushes.AliceBlue, Child = body, Padding = new(16), Margin = new(4) });
        var label = new TextBlock { Text = $"工位 {i + 1:00}", FontWeight = FontWeights.SemiBold };
        var state = new TextBlock { Text = "就绪", FontSize = 26, FontWeight = FontWeights.Bold, Margin = new(2, 8, 0, 8) };
        var sn = new TextBox { ToolTip = "扫描或输入 SN 后按回车", Text = $"DEMO-{i + 1:00}" };
        var bar = new ProgressBar { Height = 5, Margin = new(4, 8, 4, 8) };
        var start = new Button { Content = "开始测试", Background = Brushes.Teal, Foreground = Brushes.White };
        var stop = new Button { Content = "停止", IsEnabled = false };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(start); buttons.Children.Add(stop);
        foreach (var child in new UIElement[] { label, state, sn, bar, buttons }) body.Children.Add(child);
        stop.Click += (_, _) => { if (active.TryGetValue(i, out var c)) c.Cancel(); };
        sn.KeyDown += (_, e) => { if (e.Key == Key.Enter && start.IsEnabled) start.RaiseEvent(new(Button.ClickEvent)); };
        start.Click += async (_, _) =>
        {
            if (active.ContainsKey(i) || string.IsNullOrWhiteSpace(sn.Text)) { Info.Text = "请先输入 SN"; return; }
            using var c = new CancellationTokenSource();
            active.Add(i, c);
            Editor.IsEnabled = start.IsEnabled = sn.IsEnabled = false;
            stop.IsEnabled = bar.IsIndeterminate = true;
            state.Text = "运行中"; state.Foreground = Brushes.DarkSlateBlue;
            try
            {
                var json = Draft.Text; var serial = sn.Text.Trim();
                var progress = new Progress<TestEvent>(row =>
                {
                    Log.Items.Add($"{row.Time:HH:mm:ss.fff}   工位 {i + 1:00}   {row.Serial}   {row.Section}   {row.Name}   #{row.Attempt}   {row.Status}   {row.Value}   {row.Message}");
                    if (Log.Items.Count > 500) Log.Items.RemoveAt(0);
                    Log.ScrollIntoView(Log.Items[Log.Items.Count - 1]);
                });
                var result = await Task.Run(() => station.StartAsync(json, i, serial, reports, c.Token, progress));
                total++;
                if (result == StepStatus.Passed) passed++;
                state.Text = result switch { StepStatus.Passed => "PASS", StepStatus.Failed => "FAIL", StepStatus.Terminated => "已中止", _ => "ERROR" };
                state.Foreground = result == StepStatus.Passed ? Brushes.DarkGreen : Brushes.Firebrick;
                Stats(); Info.Text = "报告已写入 " + reports;
            }
            catch (Exception ex) { state.Text = "ERROR"; state.Foreground = Brushes.Firebrick; Info.Text = ex.GetBaseException().Message; }
            finally
            {
                active.Remove(i);
                Editor.IsEnabled = active.Count == 0;
                start.IsEnabled = sn.IsEnabled = true;
                stop.IsEnabled = bar.IsIndeterminate = false;
                sn.SelectAll();
            }
        };
    }
    void StopAll(object sender, RoutedEventArgs e) { foreach (var c in active.Values.ToArray()) c.Cancel(); }
    void ViewReports(object sender, RoutedEventArgs e)
    {
        try { Directory.CreateDirectory(reports); Process.Start(new ProcessStartInfo(reports) { UseShellExecute = true }); }
        catch (Exception ex) { Info.Text = ex.Message; }
    }
    void Preview()
    {
        Tree.Items.Clear();
        station.Check(Draft.Text);
        foreach (var seq in SequenceJson.Parse(Draft.Text).Sequences)
        {
            var root = new TreeViewItem { Header = seq.Name, IsExpanded = true }; Tree.Items.Add(root);
            foreach (var (title, list) in new[] { ("Setup", seq.Setup), ("Main", seq.Main), ("Cleanup", seq.Cleanup) })
            {
                var section = new TreeViewItem { Header = $"{title} ({list.Count})", IsExpanded = true }; root.Items.Add(section);
                foreach (var step in list) section.Items.Add(new TreeViewItem { Header = step.Name, ToolTip = step.Id });
            }
        }
        Info.Text = "结构、模块及表达式语法检查通过 · 未执行步骤";
    }
    void Check(object sender, RoutedEventArgs e) { try { Preview(); } catch (Exception ex) { Info.Text = ex.Message; } }
    void Open(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Filter = "测试序列|*.json" };
        if (d.ShowDialog() != true || !Discard()) return;
        try { var text = File.ReadAllText(d.FileName); station.Check(text); Draft.Text = text; saved = Draft.Text; Preview(); }
        catch (Exception ex) { Info.Text = ex.Message; }
    }
    void Save(object sender, RoutedEventArgs e)
    {
        try
        {
            Preview();
            var d = new SaveFileDialog { Filter = "测试序列|*.seq.json", FileName = "Board.seq.json" };
            if (d.ShowDialog() != true) return;
            var tmp = d.FileName + "." + Guid.NewGuid() + ".tmp";
            try { File.WriteAllText(tmp, Draft.Text); File.Move(tmp, d.FileName, true); }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
            saved = Draft.Text; Info.Text = "已保存 " + d.FileName;
        }
        catch (Exception ex) { Info.Text = ex.Message; }
    }
}
