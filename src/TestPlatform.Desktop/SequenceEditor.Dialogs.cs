using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TestPlatform;

public partial class SequenceEditor
{
    Window DialogOwner => Window.GetWindow(Sequences) ?? Application.Current.MainWindow;

    void Dialog(string title, FrameworkElement content, Func<string?>? apply = null, string accept = "确定")
    {
        var body = new DockPanel { Margin = new(16) };
        var dialog = new Window
        {
            Owner = DialogOwner, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Title = title, Width = 480, SizeToContent = SizeToContent.Height, MinWidth = 370,
            ShowInTaskbar = false, FontFamily = Sequences.FontFamily, FontSize = 13, Content = body
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0,14,0,0) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        body.Children.Add(buttons);
        var error = new TextBlock { Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap };
        DockPanel.SetDock(error, Dock.Bottom);
        body.Children.Add(error);
        body.Children.Add(content);
        if (apply != null)
        {
            var ok = new Button { Content = accept, IsDefault = true, Padding = new(18,5,18,5), Margin = new(0,0,8,0) };
            ok.Click += (_, _) =>
            {
                var message = apply();
                if (message == null) dialog.DialogResult = true;
                else error.Text = message;
            };
            buttons.Children.Add(ok);
        }
        buttons.Children.Add(new Button { Content = apply == null ? "关闭" : "取消", Padding = new(18,5,18,5), IsCancel = true });
        dialog.ShowDialog();
    }

    void RenameDialog()
    {
        var input = new TextBox { Text = NameOf(Sequence!), Padding = new(6), Margin = new(0,0,0,6) };
        input.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        Dialog("重命名序列", input, () => RenameSequence(input.Text.Trim()));
    }

    void SequenceProperties()
    {
        var seq = Sequence!;
        var name = NameOf(seq);
        var input = new TextBox { Text = name, Padding = new(6), Margin = new(0,6,0,10) };
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = "序列名称" });
        panel.Children.Add(input);
        var counts = new[] { "Setup", "Main", "Cleanup" }.Select(section => $"{section}  {(seq[section] as JsonArray)?.Count ?? 0}");
        panel.Children.Add(new TextBlock { Text = string.Join("      ", counts) });
        var callers = AllSequences.Where(s => Calls(s).Any(c => c["target"]?.ToString() == name)).Select(NameOf);
        panel.Children.Add(new TextBlock
        {
            Margin = new(0,10,0,8), TextWrapping = TextWrapping.Wrap,
            Text = $"局部变量  {(seq["locals"] as JsonObject)?.Count ?? 0}\n调用方  {string.Join("、", callers.DefaultIfEmpty("无"))}"
        });
        Dialog("序列属性", panel, () => RenameSequence(input.Text.Trim()));
    }

    void Hierarchy(JsonObject? selected, bool reverse = false)
    {
        var nodes = AllSequences.ToDictionary(NameOf);
        var edges = nodes.Keys.ToDictionary(name => name, _ => new HashSet<string>());
        foreach (var (name, seq) in nodes)
            foreach (var call in Calls(seq))
            {
                var target = call["target"]?.ToString() ?? "未设置目标";
                if (!reverse) edges[name].Add(target);
                else if (edges.TryGetValue(target, out var callers)) callers.Add(name);
            }

        var tree = new TreeView { Height = 350, Padding = new(6), BorderBrush = Brushes.LightSteelBlue };
        var visited = new HashSet<string>();
        TreeViewItem Node(string name)
        {
            var item = new TreeViewItem { Header = name == Entry ? name + "（文件入口）" : name, Padding = new(4), IsExpanded = true };
            if (!nodes.ContainsKey(name)) { item.Foreground = Brushes.Firebrick; return item; }
            item.MouseDoubleClick += (_, args) =>
            {
                args.Handled = true;
                Sequences.SelectedIndex = document!["sequences"]!.AsArray().IndexOf(nodes[name]);
                Sequences.ScrollIntoView(Sequences.SelectedItem);
                Window.GetWindow(tree)?.Close();
            };
            if (!visited.Add(name)) { item.Header = name + "（已列出）"; return item; }
            foreach (var target in edges[name]) item.Items.Add(Node(target));
            return item;
        }
        tree.Items.Add(Node(selected == null ? Entry : NameOf(selected)));
        if (selected == null)
            foreach (var name in nodes.Keys)
                if (!visited.Contains(name)) tree.Items.Add(Node(name));
        Dialog((reverse ? "调用方层级" : selected == null ? "文件调用层级" : "序列调用层级") + " · 双击定位", tree);
    }

    void CallbacksDialog()
    {
        var panel = new StackPanel();
        var stage = new ComboBox { ItemsSource = new[] { "Setup", "Cleanup" }, SelectedIndex = 0, Margin = new(0,8,0,8), Padding = new(5) };
        var targets = AllSequences.Select(NameOf).Where(n => n != Entry).ToArray();
        var target = new ComboBox { ItemsSource = targets, SelectedIndex = 0, Padding = new(5), Margin = new(0,8,0,8) };
        panel.Children.Add(new TextBlock { Text = $"在入口 {Entry} 的指定阶段末尾添加 Sequence Call。可在步骤树中编辑或删除。打开文件不会执行步骤。", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(stage);
        panel.Children.Add(new TextBlock { Text = targets.Length == 0 ? "请先新建子序列。" : "调用的子序列" });
        panel.Children.Add(target);
        if (targets.Length == 0) { Dialog("序列文件回调", panel); return; }
        Dialog("序列文件回调", panel, () => AddCallback((string)stage.SelectedItem, (string)target.SelectedItem), "添加调用");
    }

    string? AddCallback(string section, string name)
    {
        var root = document!.DeepClone().AsObject();
        var list = root["sequences"]!.AsArray();
        var entry = list.OfType<JsonObject>().Single(s => NameOf(s) == Entry);
        var steps = (entry[section] ??= new JsonArray()).AsArray();
        if (steps.OfType<JsonObject>().Any(s => s["target"]?.ToString() == name && s["type"]?.ToString() == "SequenceCall"))
            return "此阶段已有该调用";
        var call = new JsonObject(new JsonNodeOptions { PropertyNameCaseInsensitive = true })
        {
            ["name"] = $"{section} · {name}", ["id"] = Guid.NewGuid().ToString("N"),
            ["type"] = "SequenceCall", ["target"] = name
        };
        steps.Add(call);
        try { station.Check(root.ToJsonString()); }
        catch (Exception ex) { return ex.Message; }
        document = root;
        CommitList(list.IndexOf(entry));
        RefreshSteps(call, section);
        return null;
    }
}
