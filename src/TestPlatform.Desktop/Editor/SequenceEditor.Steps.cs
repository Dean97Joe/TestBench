using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TestPlatform;

public partial class SequenceEditor
{
    static JsonObject? stepClipboard;
    internal HashSet<string> Breakpoints { get; } = [];

    void ConnectStepMenu()
    {
        Steps.PreviewMouseRightButtonDown += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source && FindParent<TreeViewItem>(source) is { } item)
            {
                item.IsSelected = true;
                item.Focus();
            }
        };
        var menu = new ContextMenu { MinWidth = 200, FontFamily = Steps.FontFamily, FontSize = 13 };
        Steps.ContextMenu = menu;
        Steps.ContextMenuOpening += (_, _) => PopulateStepMenu(menu);
        Steps.PreviewKeyDown += (_, e) =>
        {
            var cmd = (Keyboard.Modifiers, e.Key) switch
            {
                (ModifierKeys.Control, Key.X) => "Cut",
                (ModifierKeys.Control, Key.C) => "Copy",
                (ModifierKeys.Control, Key.V) => "Paste",
                (ModifierKeys.None, Key.Delete) => "Delete",
                (ModifierKeys.None, Key.F9) => "Breakpoint",
                _ => null
            };
            if (cmd == null) return;
            e.Handled = true;
            if (e.IsRepeat) return;
            switch (cmd)
            {
                case "Cut": CutStep(); break;
                case "Copy": CopyStep(); break;
                case "Paste": PasteStep(); break;
                case "Delete": ChangeOrder(0); break;
                case "Breakpoint": ToggleBreakpoint(); break;
            }
        };
    }

    void PopulateStepMenu(ContextMenu menu)
    {
        menu.Items.Clear();
        var row = Selected;
        bool hasStep = row?.Step != null;
        bool hasSection = row != null && Sequence != null;

        MenuItem Add(string header, Action action, bool enabled = true, string shortcut = "", MenuItem? parent = null, bool? check = null)
        {
            var item = new MenuItem { Header = header, InputGestureText = shortcut, IsEnabled = enabled };
            if (check.HasValue) { item.IsCheckable = true; item.IsChecked = check.Value; }
            item.Click += (_, _) => action();
            (parent?.Items ?? menu.Items).Add(item);
            return item;
        }

        Add("Cut", CutStep, hasStep, "Ctrl+X");
        Add("Copy", CopyStep, hasStep, "Ctrl+C");
        Add("Paste", PasteStep, hasSection && stepClipboard != null, "Ctrl+V");
        Add("Duplicate", DuplicateStep, hasStep);
        menu.Items.Add(new Separator());
        Add("Move Up", () => ChangeOrder(-1), hasStep);
        Add("Move Down", () => ChangeOrder(1), hasStep);
        Add("Delete", () => ChangeOrder(0), hasStep, "Delete");
        menu.Items.Add(new Separator());
        var bpId = row?.Step?["id"]?.ToString() ?? "";
        Add("Toggle Breakpoint", ToggleBreakpoint, hasStep, "F9", check: hasStep && Breakpoints.Contains(bpId));
        menu.Items.Add(new Separator());

        var runMode = new MenuItem { Header = "Run Mode", IsEnabled = hasStep };
        var currentMode = row?.Step?["runMode"]?.ToString() ?? "Normal";
        bool isStructural = row?.Step?["type"]?.ToString() == "FlowControl"
            && row.Step["flow"]?["kind"]?.ToString() is string fk
            && Enum.TryParse<FlowKind>(fk, true, out var parsed)
            && FlowGraph.IsStructuralMidOrEnd(parsed);
        foreach (var mode in new[] { "Normal", "Skip", "ForcePass", "ForceFail" })
        {
            Add(mode, () => SetStepRunMode(mode), hasStep && !(isStructural && mode == "Skip"), parent: runMode, check: currentMode == mode);
        }
        menu.Items.Add(runMode);
    }

    void CopyStep()
    {
        if (Selected?.Step is not { } step) return;
        stepClipboard = step.DeepClone().AsObject();
        Notify($"已复制步骤 {step["name"]}");
    }

    void CutStep()
    {
        if (Selected is not { Step: { } step } row) return;
        stepClipboard = step.DeepClone().AsObject();
        var list = step.Parent!.AsArray();
        list.Remove(step);
        WriteDraft();
        RefreshSteps(null, row.Section);
        Notify($"已剪切步骤 {step["name"]}");
    }

    void PasteStep()
    {
        if (stepClipboard == null || Selected is not { } row || Sequence is not { } seq) return;
        var clone = stepClipboard.DeepClone().AsObject();
        clone["id"] = Guid.NewGuid().ToString("N");
        var list = (seq[row.Section] ??= new JsonArray()).AsArray();
        int pos = row.Step == null ? list.Count : list.IndexOf(row.Step) + 1;
        list.Insert(pos, clone);
        WriteDraft();
        RefreshSteps(clone, row.Section);
        Notify($"已粘贴步骤 {clone["name"]}");
    }

    void DuplicateStep()
    {
        if (Selected is not { Step: { } step } row) return;
        var clone = step.DeepClone().AsObject();
        clone["id"] = Guid.NewGuid().ToString("N");
        var list = step.Parent!.AsArray();
        list.Insert(list.IndexOf(step) + 1, clone);
        WriteDraft();
        RefreshSteps(clone, row.Section);
    }

    void ToggleBreakpoint()
    {
        if (Selected is not { Step: { } step } row) return;
        var id = step["id"]?.ToString();
        if (string.IsNullOrEmpty(id)) return;
        if (!Breakpoints.Remove(id)) Breakpoints.Add(id);
        RefreshSteps(step, row.Section);
    }

    void SetStepRunMode(string mode)
    {
        if (Selected is not { Step: { } step } row) return;
        if (mode == "Normal") step.Remove("runMode");
        else step["runMode"] = mode;
        WriteDraft();
        RefreshSteps(step, row.Section);
    }

    static JsonNode? ParseInputLiteral(string text)
    {
        if (double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) && double.IsFinite(d))
            return JsonValue.Create(d);
        if (bool.TryParse(text, out var b)) return JsonValue.Create(b);
        if (text.StartsWith('[') && text.EndsWith(']'))
        {
            try { if (JsonNode.Parse(text) is JsonArray arr) return arr; } catch { }
        }
        return JsonValue.Create(text);
    }

    void AddMapEditor(string title, string propKey, JsonObject step, Action changed, bool parseTyped)
    {
        var box = new StackPanel { Width = 320, Margin = new(4,0,9,8) };
        box.Children.Add(new TextBlock { Text = title, Foreground = System.Windows.Media.Brushes.SlateGray });
        var rows = new StackPanel { Margin = new(0,3,0,0) };
        box.Children.Add(rows);

        void Rebuild()
        {
            rows.Children.Clear();
            var map = step[propKey] as JsonObject;
            if (map != null)
            {
                foreach (var pair in map.ToList())
                {
                    var key = pair.Key;
                    var line = new DockPanel { Margin = new(0,0,0,3) };
                    var del = new Button { Content = "×", Width = 22, Padding = new(0), Margin = new(4,0,0,0), ToolTip = "删除" };
                    DockPanel.SetDock(del, Dock.Right);
                    var keyText = new TextBlock { Text = key, Width = 95, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = key };
                    DockPanel.SetDock(keyText, Dock.Left);
                    var valBox = new TextBox { Text = pair.Value is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : pair.Value?.ToJsonString() ?? "", Padding = new(4,2,4,2) };
                    valBox.TextChanged += (_, _) =>
                    {
                        map[key] = parseTyped ? ParseInputLiteral(valBox.Text) : JsonValue.Create(valBox.Text);
                        changed();
                    };
                    del.Click += (_, _) =>
                    {
                        map.Remove(key);
                        if (map.Count == 0) step.Remove(propKey);
                        changed();
                        Rebuild();
                    };
                    line.Children.Add(del);
                    line.Children.Add(keyText);
                    line.Children.Add(valBox);
                    rows.Children.Add(line);
                }
            }
            var addLine = new DockPanel { Margin = new(0,2,0,0) };
            var addBtn = new Button { Content = "+", Width = 22, Padding = new(0), Margin = new(4,0,0,0), ToolTip = "添加项" };
            DockPanel.SetDock(addBtn, Dock.Right);
            var newKey = new TextBox { Width = 92, Padding = new(4,2,4,2), Margin = new(0,0,4,0), ToolTip = "键名" };
            DockPanel.SetDock(newKey, Dock.Left);
            var newVal = new TextBox { Padding = new(4,2,4,2), ToolTip = "值" };
            addBtn.Click += (_, _) =>
            {
                var k = newKey.Text.Trim();
                if (string.IsNullOrEmpty(k)) return;
                var target = (step[propKey] ??= new JsonObject()).AsObject();
                target[k] = parseTyped ? ParseInputLiteral(newVal.Text) : JsonValue.Create(newVal.Text);
                changed();
                Rebuild();
            };
            addLine.Children.Add(addBtn);
            addLine.Children.Add(newKey);
            addLine.Children.Add(newVal);
            rows.Children.Add(addLine);
        }

        Rebuild();
        Properties.Children.Add(box);
    }
}
