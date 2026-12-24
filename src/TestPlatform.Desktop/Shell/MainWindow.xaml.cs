using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace TestPlatform;

public partial class MainWindow : Window
{
    readonly Station station = new();
    readonly UpdateService updater = new();
    SequenceEditor? Current => (Files.SelectedItem as ListBoxItem)?.Tag as SequenceEditor;
    int untitled;
    readonly SequenceClipboard sequenceClipboard = new();

    public MainWindow()
    {
        InitializeComponent();
        InitializeDocks();
        OpenPath(SequenceJson.Sample);
        PreviewKeyDown += Shortcuts;
        Closing += (_, e) =>
        {
            if (active.Count != 0)
            {
                e.Cancel = true;
                StopAll(this, new());
                Info.Text = "正在清理，完成后请再次关闭";
                return;
            }
            foreach (ListBoxItem tab in Files.Items)
                if (!ConfirmClose((SequenceEditor)tab.Tag)) { e.Cancel = true; return; }
        };
        Closed += (_, _) => { updater.Dispose(); station.Dispose(); };
        Loaded += async (_, _) =>
        {
            var settings = updater.LoadSettings();
            AutoCheckUpdateMenu.IsChecked = settings.AutoCheckOnStartup;
            if (!settings.AutoCheckOnStartup) return;
            try
            {
                var res = await updater.CheckAsync();
                if (res.HasUpdate) Info.Text = $"发现新版本 {res.TagName}，请在「帮助 → 检查更新」查看";
            }
            catch
            {
                // Offline or unreachable network: stay silent on startup.
            }
        };
    }

    void Shortcuts(object sender, KeyEventArgs e)
    {
        var keys = Keyboard.Modifiers;
        if (!Shell.IsVisible)
        {
            if (activeDebug == null) return;
            RoutedEventHandler? dbg = (keys, e.Key) switch
            {
                (ModifierKeys.None, Key.F5) => DebugContinue,
                (ModifierKeys.None, Key.F10) => DebugStepOver,
                (ModifierKeys.None, Key.F11) => DebugStepInto,
                (ModifierKeys.Shift, Key.F11) => DebugStepOut,
                _ => null
            };
            if (dbg == null) return;
            e.Handled = true;
            if (!e.IsRepeat) dbg(this, e);
            return;
        }
        RoutedEventHandler? handler = (keys, e.Key) switch
        {
            (ModifierKeys.Control, Key.N) => NewFile,
            (ModifierKeys.Control, Key.O) => Open,
            (ModifierKeys.Control, Key.S) => SaveCurrent,
            (ModifierKeys.Control | ModifierKeys.Shift, Key.S) => Save,
            (ModifierKeys.Control, Key.W) => CloseCurrent,
            (ModifierKeys.None, Key.F5) => Run,
            (ModifierKeys.None, Key.F7) => Check,
            _ => null
        };
        if (handler == null) return;
        e.Handled = true;
        if (!e.IsRepeat) handler(this, e);
    }

    ListBoxItem? FindFile(string path) => Files.Items.OfType<ListBoxItem>().FirstOrDefault(tab =>
        string.Equals(((SequenceEditor)tab.Tag).PathName, path, StringComparison.OrdinalIgnoreCase));

    void AddTab(SequenceEditor editor)
    {
        editor.ConnectSequenceMenu(sequenceClipboard, RunSequence);
        var title = new TextBlock { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 245, TextTrimming = TextTrimming.CharacterEllipsis };
        var close = new Button { Style = (Style)FindResource("Tool"), Content = "\uE711", FontSize = 10,
            Padding = new(5), Margin = new(9,0,0,0), ToolTip = "关闭文件" };
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(new TextBlock { FontFamily = new("Segoe MDL2 Assets"), Text = "\uE8A5", VerticalAlignment = VerticalAlignment.Center,
            Margin = new(0,0,7,0), Foreground = Brushes.SteelBlue });
        panel.Children.Add(title);
        panel.Children.Add(close);
        var tab = new ListBoxItem { Content = panel, Tag = editor };
        close.Click += (_, _) => CloseTab(tab);
        void Update()
        {
            title.Text = editor.Caption;
            tab.ToolTip = editor.PathName ?? editor.Caption;
            if (Current == editor) RefreshStatus(editor);
        }
        editor.Updated += Update;
        Update();
        Files.Items.Add(tab);
        Files.SelectedItem = tab;
    }

    void SwitchFile(object sender, SelectionChangedEventArgs e)
    {
        var editor = Current;
        if (editor == null)
        {
            BindViews(null);
            CountLabel.Text = Info.Text = "";
            return;
        }
        BindViews(editor);
        RefreshStatus(editor);
        Files.ScrollIntoView(Files.SelectedItem);
    }

    void RefreshStatus(SequenceEditor editor)
    {
        Info.Text = editor.Status;
        CountLabel.Text = editor.Count;
        stepTree.Title = editor.StepTitle;
        Title = "TestPlatform  ·  " + editor.Caption;
    }

    void NewFile(object sender, RoutedEventArgs e)
    {
        const string json = """
            {
              "schemaVersion":"1.0","name":"Untitled",
              "sequences":[{"name":"MainSequence","setup":[],"main":[],"cleanup":[]}]
            }
            """;
        AddTab(new SequenceEditor(station, null, json, ++untitled));
    }

    void OpenPath(string path)
    {
        path = Path.GetFullPath(path);
        if (FindFile(path) is { } tab) { Files.SelectedItem = tab; return; }
        AddTab(new SequenceEditor(station, path, File.ReadAllText(path)));
    }

    void Open(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Multiselect = true, Filter = "TestPlatform 工程|*.gkproj" };
        if (dialog.ShowDialog(this) != true) return;
        foreach (var path in dialog.FileNames)
        {
            try { OpenPath(path); }
            catch (Exception ex) { MessageBox.Show(this, path + "\n" + ex.Message, "无法打开序列"); }
        }
    }

    bool SaveAs(SequenceEditor editor)
    {
        try
        {
            station.Check(editor.Draft.Text);
            var dialog = new SaveFileDialog { Filter = "TestPlatform 工程|*.gkproj", FileName = editor.Caption.TrimEnd(' ', '*') };
            if (dialog.ShowDialog(this) != true) return false;
            SaveTo(editor, dialog.FileName);
            return true;
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "保存失败"); return false; }
    }

    void SaveTo(SequenceEditor editor, string path)
    {
        path = Path.GetFullPath(path);
        if (FindFile(path)?.Tag is SequenceEditor other && other != editor)
            throw new IOException("目标文件已在其他标签打开，请换一个文件名。");
        string json = editor.Draft.Text;
        station.Check(json);
        var tmp = path + "." + Guid.NewGuid() + ".tmp";
        try { File.WriteAllText(tmp, json); File.Move(tmp, path, true); }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
        editor.MarkSaved(path);
    }

    bool ConfirmClose(SequenceEditor editor)
    {
        if (!editor.Dirty) return true;
        return MessageBox.Show(this, $"保存对 {editor.PathName ?? editor.Caption} 的修改？", "关闭文件",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) switch
        {
            MessageBoxResult.Yes => SaveAs(editor),
            MessageBoxResult.No => true,
            _ => false
        };
    }

    void CloseTab(ListBoxItem tab)
    {
        if (!ConfirmClose((SequenceEditor)tab.Tag)) return;
        int index = Files.Items.IndexOf(tab);
        if (tab.IsSelected && Files.Items.Count > 1) Files.SelectedIndex = index == 0 ? 1 : index - 1;
        Files.Items.Remove(tab);
        if (Files.Items.Count == 0) Title = "TestPlatform  ·  序列编辑器";
    }

    void CloseCurrent(object sender, RoutedEventArgs e) { if (Files.SelectedItem is ListBoxItem tab) CloseTab(tab); }
    void SaveCurrent(object sender, RoutedEventArgs e)
    {
        if (Current is not { } editor) return;
        if (editor.PathName != null)
        {
            try { SaveTo(editor, editor.PathName); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "保存失败"); }
        }
        else SaveAs(editor);
    }
    void Save(object sender, RoutedEventArgs e) { if (Current != null) SaveAs(Current); }
    void CloseWindow(object sender, RoutedEventArgs e) => Close();
    void AddSequence(object sender, RoutedEventArgs e) => Current?.AddSequence();
    void MoveUp(object sender, RoutedEventArgs e) => Current?.ChangeOrder(-1);
    void MoveDown(object sender, RoutedEventArgs e) => Current?.ChangeOrder(1);
    void RemoveStep(object sender, RoutedEventArgs e) => Current?.ChangeOrder(0);
    void ShowSource(object sender, RoutedEventArgs e) => ShowProperties(2);
    void Analyze(object sender, RoutedEventArgs e) => ShowProperties(1);

    void Check(object sender, RoutedEventArgs e)
    {
        Current?.Check();
        if (Current?.Bottom.SelectedIndex == 1) ShowProperties(1);
    }

    void CheckUpdates(object sender, RoutedEventArgs e)
    {
        if (active.Count != 0)
        {
            MessageBox.Show(this, "正在执行测试，请待测试完成后再检查更新。", "检查更新");
            return;
        }
        var dlg = new UpdateDialog(updater) { Owner = this };
        dlg.ShowDialog();
        AutoCheckUpdateMenu.IsChecked = updater.LoadSettings().AutoCheckOnStartup;
    }

    void ToggleAutoCheckUpdate(object sender, RoutedEventArgs e)
    {
        var s = updater.LoadSettings();
        s.AutoCheckOnStartup = AutoCheckUpdateMenu.IsChecked;
        updater.SaveSettings(s);
    }

    void Help(object sender, RoutedEventArgs e) => MessageBox.Show(this,
        "双击步骤类型，插入到所选段或步骤后。编辑 JSON 后按 F7 检查。\n拖动窗格标题停靠或悬浮。在视图菜单锁定、隐藏或恢复窗格。\n按 F5 运行文件入口，右键序列可单独运行。", "序列编辑器");
}
