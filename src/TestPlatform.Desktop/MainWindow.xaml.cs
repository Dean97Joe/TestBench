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
    string file = Path.GetFileName(SequenceJson.Sample);
    bool Discard() => Draft.Text == saved || MessageBox.Show("放弃未保存的序列修改？", "序列草稿", MessageBoxButton.YesNo) == MessageBoxResult.Yes;
    public MainWindow()
    {
        InitializeComponent();
        Modules.ItemsSource = station.Plugins.Keys;
        Draft.Text = File.ReadAllText(SequenceJson.Sample); saved = Draft.Text;
        Draft.TextChanged += (_, _) => { ClearPreview(); Info.Text = "草稿已修改，请重新检查"; };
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
    void ClearPreview()
    {
        Tree.Items.Clear();
        Properties.Children.Clear();
        FileLabel.Text = file + (Draft.Text == saved ? "" : " *");
    }

    void Inspect(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        Properties.Children.Clear();
        if (e.NewValue is not TreeViewItem { Tag: StepDefinition step }) return;
        void Field(string label, string value)
        {
            Properties.Children.Add(new TextBlock { Text = label, Foreground = Brushes.SlateGray, FontSize = 12 });
            Properties.Children.Add(new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, Margin = new(0, 3, 0, 14) });
        }
        Field("名称", step.Name);
        Field("步骤 ID", step.Id);
        Field("类型", step.Type.ToString());
        Field("模块", step.ModuleKey ?? "—");
        Field("超时", $"{step.TimeoutMs} ms");
        Field("失败处理", step.OnFail.ToString());
    }

    void Stats() => Yield.Text = $"通过 {passed}   /   完成 {total}      良率 {(total == 0 ? "—" : ((double)passed / total).ToString("P1"))}";
    void AddSocket(int i)
    {
        var body = new StackPanel();
        var card = new Border { Style = (Style)FindResource("Panel"), Child = body, Padding = new(20,16,20,16), Margin = new(6,0,6,0) };
        Cards.Children.Add(card);
        var heading = new DockPanel();
        var state = new TextBlock { Text = "就绪", FontSize = 21, FontWeight = FontWeights.Bold, Foreground = Brushes.Teal };
        DockPanel.SetDock(state, Dock.Right);
        heading.Children.Add(state);
        heading.Children.Add(new TextBlock { Text = $"工位  {i + 1:00}", FontSize = 20, FontWeight = FontWeights.SemiBold });
        var label = new TextBlock { Text = "产品序列号  /  SN", Foreground = Brushes.SlateGray, Margin = new(0,14,0,6) };
        var sn = new TextBox { ToolTip = "扫描或输入 SN 后按回车", Text = $"DEMO-{i + 1:00}", FontSize = 19,
            FontFamily = new("Consolas, Microsoft YaHei UI"), Padding = new(10,7,10,7), BorderBrush = Brushes.LightSteelBlue };
        var bar = new ProgressBar { Height = 3, Margin = new(0,10,0,10), BorderThickness = new(0), Foreground = Brushes.Teal, Background = Brushes.AliceBlue };
        var start = new Button { Content = "▶   开始测试", Background = Brushes.Teal, Foreground = Brushes.White, Margin = new(0,0,8,0), FontSize = 15 };
        var stop = new Button { Content = "■   停止", IsEnabled = false, Width = 100, Margin = new(0) };
        var buttons = new DockPanel();
        DockPanel.SetDock(stop, Dock.Right);
        buttons.Children.Add(stop); buttons.Children.Add(start);
        foreach (var child in new UIElement[] { heading, label, sn, bar, buttons }) body.Children.Add(child);
        stop.Click += (_, _) => { if (active.TryGetValue(i, out var c)) c.Cancel(); };
        sn.KeyDown += (_, e) => { if (e.Key == Key.Enter && start.IsEnabled) start.RaiseEvent(new(Button.ClickEvent)); };
        start.Click += async (_, _) =>
        {
            if (active.ContainsKey(i) || string.IsNullOrWhiteSpace(sn.Text)) { Info.Text = "请先输入 SN"; return; }
            using var c = new CancellationTokenSource();
            active.Add(i, c);
            Editor.IsEnabled = start.IsEnabled = sn.IsEnabled = false;
            StopBoth.IsEnabled = stop.IsEnabled = bar.IsIndeterminate = true;
            state.Text = "运行中"; state.Foreground = Brushes.DarkSlateBlue;
            try
            {
                var json = Draft.Text; var serial = sn.Text.Trim();
                var progress = new Progress<TestEvent>(row =>
                {
                    Log.Items.Add(new
                    {
                        Time = row.Time.ToString("HH:mm:ss.fff"), Socket = $"{i + 1:00}", row.Serial,
                        row.Section, row.Name, row.Attempt, row.Status, row.Value, row.Message
                    });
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
                StopBoth.IsEnabled = active.Count > 0;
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
        ClearPreview();
        TreeViewItem? first = null;
        station.Check(Draft.Text);
        foreach (var seq in SequenceJson.Parse(Draft.Text).Sequences)
        {
            var root = new TreeViewItem { Header = seq.Name, IsExpanded = true }; Tree.Items.Add(root);
            foreach (var (title, list) in new[] { ("Setup", seq.Setup), ("Main", seq.Main), ("Cleanup", seq.Cleanup) })
            {
                var section = new TreeViewItem { Header = $"{title} ({list.Count})", IsExpanded = true }; root.Items.Add(section);
                foreach (var step in list)
                {
                    var item = new TreeViewItem { Header = step.Name, ToolTip = step.Id, Tag = step };
                    section.Items.Add(item);
                    first ??= item;
                }
            }
        }
        if (first != null) first.IsSelected = true;
        Info.Text = "结构、模块及表达式语法检查通过 · 未执行步骤";
    }
    void Check(object sender, RoutedEventArgs e) { try { Preview(); } catch (Exception ex) { Info.Text = ex.Message; } }
    void Open(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Filter = "测试序列|*.json" };
        if (d.ShowDialog() != true || !Discard()) return;
        try { var text = File.ReadAllText(d.FileName); station.Check(text); Draft.Text = text; saved = Draft.Text; file = d.SafeFileName; Preview(); }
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
            saved = Draft.Text; file = FileLabel.Text = d.SafeFileName; Info.Text = "已保存 " + d.FileName;
        }
        catch (Exception ex) { Info.Text = ex.Message; }
    }
}
