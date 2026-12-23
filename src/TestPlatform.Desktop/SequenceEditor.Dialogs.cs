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

    CallbackChoice[] CallbackRows()
    {
        var rows = new List<CallbackChoice>();
        foreach (var id in SequenceCallbacks.All)
        {
            var seq = AllSequences.FirstOrDefault(s => SequenceCallbacks.Match(NameOf(s)) == id);
            bool entry = id == CallbackId.MainSequence;
            string? reason = entry ? $"文件入口 · {Entry}" :
                seq != null && Referenced(NameOf(seq)) ? "请先移除调用此序列的步骤" : null;
            rows.Add(new CallbackChoice(id, entry || seq != null, reason));
        }
        return rows.ToArray();
    }

    void CallbacksDialog()
    {
        var rows = CallbackRows();
        var picker = new CallbackPicker(Caption, rows) { Owner = DialogOwner };
        if (picker.ShowDialog() != true) return;
        ApplyCallbacks(rows, names => MessageBox.Show(DialogOwner,
            $"以下回调含有步骤或变量，移除后将丢失这些内容。确定移除？\n{string.Join("、", names)}",
            "移除回调", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes);
    }

    void ApplyCallbacks(CallbackChoice[] rows, Func<string[], bool> confirm)
    {
        var list = document!["sequences"]!.AsArray();
        var previous = Sequence;
        var remove = new List<JsonObject>();
        var add = new List<JsonObject>();
        foreach (var row in rows.Where(r => r.Editable))
        {
            var seq = AllSequences.FirstOrDefault(s => SequenceCallbacks.Match(NameOf(s)) == row.Id);
            if (row.Selected && seq == null) add.Add(EmptySequence(row.Name));
            if (!row.Selected && seq != null) remove.Add(seq);
        }
        if (remove.Count == 0 && add.Count == 0) return;
        var populated = remove.Where(s => StepsIn(s).Any() || s["locals"] is JsonObject { Count: > 0 }).Select(NameOf).ToArray();
        if (populated.Length != 0 && !confirm(populated)) return;
        foreach (var seq in remove) list.Remove(seq);
        foreach (var seq in add) list.Add(seq);
        var focus = add.FirstOrDefault() ?? previous;
        CommitList(Math.Max(0, list.IndexOf(focus)));
        Notify($"回调已更新，新增 {add.Count} 个，移除 {remove.Count} 个");
    }
}
