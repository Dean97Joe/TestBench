using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TestPlatform;

// Shared only by the tabs of one workstation. Copies never hold a live document.
internal sealed class SequenceClipboard
{
    internal Guid Source;
    internal List<JsonObject> Copies = [];
}

public partial class SequenceEditor
{
    static readonly Brush CallbackBackground = new SolidColorBrush(Color.FromRgb(186, 231, 197));
    static readonly Brush UserBackground = new SolidColorBrush(Color.FromRgb(215, 235, 255));
    readonly Guid tabId = Guid.NewGuid();
    bool compact, showCounts, showEntry = true;
    string Entry => document?["entrySequence"]?.ToString() ?? SequenceFile.DefaultEntry;
    static string NameOf(JsonObject seq) => seq["name"]?.ToString() ?? SequenceFile.DefaultEntry;
    IEnumerable<JsonObject> AllSequences => document?["sequences"]?.AsArray().OfType<JsonObject>() ?? [];
    static IEnumerable<JsonObject> StepsIn(JsonObject seq) =>
        new[] { "setup", "main", "cleanup" }.SelectMany(key => seq[key]?.AsArray().OfType<JsonObject>() ?? []);
    static IEnumerable<JsonObject> Calls(JsonObject seq) => StepsIn(seq).Where(step =>
        string.Equals(step["type"]?.ToString(), "SequenceCall", StringComparison.OrdinalIgnoreCase));
    bool Referenced(string name) => AllSequences.SelectMany(Calls).Any(call => call["target"]?.ToString() == name);

    internal void ConnectSequenceMenu(SequenceClipboard clipboard, Action<string> run)
    {
        Sequences.PreviewMouseRightButtonDown += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source &&
                ItemsControl.ContainerFromElement(Sequences, source) is ListBoxItem row)
            {
                row.IsSelected = true;
                row.Focus();
            }
        };
        var menu = new ContextMenu { MinWidth = 265, FontFamily = Sequences.FontFamily, FontSize = 13 };
        Sequences.ContextMenu = menu;
        Sequences.ContextMenuOpening += (_, _) => Populate(menu, clipboard, run);
        Sequences.PreviewKeyDown += (_, e) =>
        {
            var command = (Keyboard.Modifiers, e.Key) switch
            {
                (ModifierKeys.Control, Key.X) => "Cut",
                (ModifierKeys.Control, Key.C) => "Copy",
                (ModifierKeys.Control, Key.V) => "Paste",
                (ModifierKeys.None, Key.Delete) => "Delete",
                (ModifierKeys.None, Key.F2) => "Rename",
                _ => null
            };
            if (command == null) return;
            e.Handled = true;
            if (e.IsRepeat) return;
            Populate(menu, clipboard, run);
            var action = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, command));
            if (action.IsEnabled) action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            else if (action.ToolTip is string reason) Notify(reason);
        };
    }

    void Populate(ContextMenu menu, SequenceClipboard clipboard, Action<string> run)
    {
        menu.Items.Clear();
        var seq = Sequence;
        var name = seq == null ? "" : NameOf(seq);
        bool child = seq != null && name != Entry;
        bool canRemove = child && !Referenced(name);
        string protection = child ? "请先移除调用此序列的步骤" : "文件入口序列受保护";
        var index = Sequences.SelectedIndex;
        var style = new Style(typeof(MenuItem));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6,4,6,4)));
        menu.Resources[typeof(MenuItem)] = style;

        MenuItem Add(string title, Action? action = null, bool enabled = true, string shortcut = "",
            string? icon = null, MenuItem? parent = null, string? reason = null, bool? check = null)
        {
            var item = new MenuItem { Header = title, InputGestureText = shortcut, IsEnabled = enabled };
            if (icon != null)
                item.Icon = new TextBlock { Text = icon, FontFamily = new("Segoe MDL2 Assets"),
                    Foreground = title.StartsWith("Run ") ? Brushes.SeaGreen : Brushes.SlateGray };
            if (!enabled && reason != null) { item.ToolTip = reason; ToolTipService.SetShowOnDisabled(item, true); }
            if (check != null) { item.IsCheckable = true; item.IsChecked = check.Value; }
            if (action != null) item.Click += (_, _) => action();
            (parent?.Items ?? menu.Items).Add(item);
            return item;
        }
        void Separator() => menu.Items.Add(new Separator());

        Add("New Sequence", AddSequence, document != null);
        Separator();
        Add(seq == null ? "Run" : "Run " + name.Replace("_", "__"), () => run(name), seq != null, icon: "\uE768");
        Separator();
        Add("Cut", () => { CopyTo(clipboard); RemoveSequence(); }, canRemove, "Ctrl+X", "\uE8C6", reason: protection);
        Add("Copy", () => CopyTo(clipboard), child, "Ctrl+C", "\uE8C8", reason: "文件入口序列受保护");
        Add("Paste", () => Paste(clipboard), document != null && clipboard.Copies.Count > 0, "Ctrl+V", "\uE77F");
        Add("Delete", () =>
        {
            if (MessageBox.Show(DialogOwner, $"删除序列 {name}？", "删除序列", MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes) RemoveSequence();
        }, canRemove, "Delete", reason: protection);
        Add("Rename", RenameDialog, seq != null, "F2");
        Separator();
        var advanced = Add("Advanced", enabled: seq != null);
        Add("Move Up", () => MoveSequence(-1), index > 0, parent: advanced);
        Add("Move Down", () => MoveSequence(1), index >= 0 && index < Sequences.Items.Count-1, parent: advanced);
        Add("Duplicate", () => { var copy = new SequenceClipboard(); CopyTo(copy); Paste(copy); }, child, parent: advanced);
        Separator();
        Add("Sequence File Callbacks...", CallbacksDialog, document != null);
        Add("Sequence Properties...", SequenceProperties, child);
        Separator();
        Add("Display Sequence Hierarchy", () => Hierarchy(seq), seq != null && Calls(seq).Any());
        Add("Display File Hierarchy", () => Hierarchy(null), document != null);
        var hierarchy = Add("Display Hierarchy Using", enabled: seq != null);
        Add("Called Sequences", () => Hierarchy(seq), parent: hierarchy);
        Add("Calling Sequences", () => Hierarchy(seq, true), parent: hierarchy);
        Separator();
        var view = Add("View");
        Add("Compact", () => { compact = !compact; UpdateSequenceRows(); }, parent: view, check: compact);
        Add("Show Header", () => SequenceHeader.Visibility = SequenceHeader.IsVisible ? Visibility.Collapsed : Visibility.Visible,
            parent: view, check: SequenceHeader.Visibility == Visibility.Visible);
        Separator();
        var columns = Add("Columns");
        Add("Entry Indicator", () => { showEntry = !showEntry; UpdateSequenceRows(); }, parent: columns, check: showEntry);
        Add("Step Count", () => { showCounts = !showCounts; UpdateSequenceRows(); }, parent: columns, check: showCounts);
    }

    void UpdateSequenceRows()
    {
        SequenceHeader.Text = showCounts ? "序列名称    /    步骤数" : "序列名称";
        foreach (ListBoxItem row in Sequences.Items)
        {
            var seq = (JsonObject)row.Tag;
            var name = NameOf(seq);
            row.Padding = new(7, compact ? 2 : 6, 7, compact ? 2 : 6);
            var callback = name == Entry ? CallbackId.MainSequence : SequenceCallbacks.Match(name);
            row.Background = callback.HasValue ? CallbackBackground : UserBackground;
            row.ToolTip = callback.HasValue ? $"{name} · {callback.Value.Category()}" : name;
            var content = new DockPanel();
            if (showEntry) content.Children.Add(new TextBlock { Width = 20, Text = name == Entry ? "▶" : "▤" });
            if (showCounts)
            {
                var count = new TextBlock { Text = StepsIn(seq).Count().ToString(), Margin = new(10,0,0,0) };
                DockPanel.SetDock(count, Dock.Right);
                content.Children.Add(count);
            }
            content.Children.Add(new TextBlock { Text = name });
            row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            row.Content = content;
        }
    }

    void CommitList(int index)
    {
        WriteDraft();
        LoadDocument(document!, index);
    }

    void MoveSequence(int offset)
    {
        var seq = Sequence!;
        int index = Sequences.SelectedIndex;
        var list = document!["sequences"]!.AsArray();
        list.RemoveAt(index);
        list.Insert(index + offset, seq);
        CommitList(index + offset);
    }

    void RemoveSequence()
    {
        if (Sequence == null || NameOf(Sequence) == Entry || Referenced(NameOf(Sequence))) return;
        var list = document!["sequences"]!.AsArray();
        int index = Sequences.SelectedIndex;
        list.RemoveAt(index);
        CommitList(Math.Min(index, list.Count - 1));
    }

    string? RenameSequence(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl)) return "请输入有效的序列名称";
        var seq = Sequence!;
        var old = NameOf(seq);
        if (name == old) return null;
        if (old == Entry && SequenceCallbacks.Match(name) is { } id && id != CallbackId.MainSequence)
            return "文件入口不能占用其他回调名称";
        if (old != Entry && SequenceCallbacks.Match(name) == CallbackId.MainSequence)
            return "MainSequence 由文件入口实现";
        if (AllSequences.Any(s => s != seq && string.Equals(NameOf(s), name, StringComparison.OrdinalIgnoreCase)))
            return "已存在同名序列";
        if (old == Entry)
        {
            if (name == SequenceFile.DefaultEntry) document!.Remove("entrySequence");
            else document!["entrySequence"] = name;
        }
        seq["name"] = name;
        foreach (var call in AllSequences.SelectMany(Calls))
            if (call["target"]?.ToString() == old) call["target"] = name;
        CommitList(Sequences.SelectedIndex);
        return null;
    }

    void CopyTo(SequenceClipboard clipboard)
    {
        var nodes = AllSequences.ToDictionary(NameOf);
        var queue = new Queue<JsonObject>();
        var visited = new HashSet<string>();
        queue.Enqueue(Sequence!);
        clipboard.Source = tabId;
        clipboard.Copies = [];
        while (queue.TryDequeue(out var seq))
        {
            if (!visited.Add(NameOf(seq))) continue;
            clipboard.Copies.Add(seq.DeepClone().AsObject());
            foreach (var call in Calls(seq))
                if (nodes.TryGetValue(call["target"]?.ToString() ?? "", out var target)) queue.Enqueue(target);
        }
    }

    void Paste(SequenceClipboard clipboard)
    {
        var list = document!["sequences"]!.AsArray();
        var names = AllSequences.Select(NameOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
        names.Add(SequenceFile.DefaultEntry);
        var copies = clipboard.Copies.Where((s,i) => i == 0 || clipboard.Source != tabId || !names.Contains(NameOf(s)))
            .Select(s => s.DeepClone().AsObject()).ToList();
        var replacements = new Dictionary<string,string>();
        foreach (var copy in copies)
        {
            var original = NameOf(copy);
            var name = original;
            int suffix = 2;
            while (!names.Add(name)) name = $"{original}_{suffix++}";
            replacements.Add(original, name);
            copy["name"] = name;
        }
        foreach (var copy in copies)
            foreach (var call in Calls(copy))
                if (replacements.TryGetValue(call["target"]?.ToString() ?? "", out var name)) call["target"] = name;
        int index = Sequences.SelectedIndex + 1;
        for (int i = 0; i < copies.Count; i++) list.Insert(index + i, copies[i]);
        CommitList(index);
        Notify($"已粘贴 {copies.Count} 个序列，请按 F7 检查文件变量与模块");
    }
}
