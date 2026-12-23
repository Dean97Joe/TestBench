using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TestPlatform;

public partial class SequenceEditor : Grid
{
    readonly Station station;
    string saved;
    string file;
    internal string? PathName { get; private set; }
    internal bool Dirty => saved != Draft.Text;
    internal string Caption => file + (Dirty ? " *" : "");
    internal string Status { get; private set; } = "";
    internal string Count { get; private set; } = "";
    internal string StepTitle { get; private set; } = "步骤树";
    internal event Action? Updated;

    // The docking host owns the layout. Each file owns its five independent views.
    internal SequenceEditor(Station station, string? path, string text, int untitled = 0)
    {
        this.station = station;
        InitializeComponent();
        Children.Clear();
        BuildPalette();
        Modules.ItemsSource = station.Plugins.Keys;
        PathName = path;
        file = path == null ? $"未命名 {untitled}.seq.json" : System.IO.Path.GetFileName(path);
        Draft.Text = text;
        saved = path == null ? "" : Draft.Text;
        Draft.TextChanged += (_, _) => DraftChanged();
        if (path == null)
        {
            LoadDocument(JsonNode.Parse(text, new JsonNodeOptions { PropertyNameCaseInsensitive = true })!.AsObject());
            Notify("双击步骤类型，在 Main 段插入步骤");
        }
        else Preview();
    }

    internal void MarkSaved(string path)
    {
        PathName = path;
        file = System.IO.Path.GetFileName(path);
        saved = Draft.Text;
        Notify("已保存 " + path);
    }

    internal void Notify(string message)
    {
        Status = message;
        Updated?.Invoke();
    }
    static readonly JsonSerializerOptions Pretty = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    JsonObject? document;
    bool writing;
    record Row(string Section, JsonObject? Step);
    Row? Selected => (Steps.SelectedItem as TreeViewItem)?.Tag as Row;
    JsonObject? Sequence => (Sequences.SelectedItem as ListBoxItem)?.Tag as JsonObject;

    void DraftChanged()
    {
        Notify(Analysis.Text = "草稿已修改，请检查后运行");
        if (writing) return;
        document = null;
        Sequences.Items.Clear();
        Steps.Items.Clear();
        Variables.Items.Clear();
        Properties.Children.Clear();
        EnabledSetting.Content = null;
        Count = "";
        StepTitle = "步骤树";
        Updated?.Invoke();
        SettingsTitle.Text = "请先检查 JSON 源码";
    }

    void WriteDraft()
    {
        writing = true;
        try { Draft.Text = document!.ToJsonString(Pretty); }
        finally { writing = false; }
    }

    void Preview()
    {
        station.Check(Draft.Text);
        var root = JsonNode.Parse(Draft.Text, new JsonNodeOptions { PropertyNameCaseInsensitive = true })!.AsObject();
        LoadDocument(root);
        Notify(Analysis.Text = "结构、模块及表达式语法检查通过 · 未执行步骤");
    }

    void LoadDocument(JsonObject root, int selectedIndex = 0)
    {
        document = root;
        Sequences.Items.Clear();
        foreach (var node in root["sequences"]!.AsArray())
        {
            var item = new ListBoxItem { Tag = node };
            Sequences.Items.Add(item);
        }
        UpdateSequenceRows();
        Sequences.SelectedIndex = selectedIndex;
        Sequences.ScrollIntoView(Sequences.SelectedItem);
    }

    void SelectSequence(object sender, SelectionChangedEventArgs e)
    {
        if (Sequence is not { } seq) return;
        StepTitle = "步骤树   /   " + (seq["name"]?.ToString() ?? "MainSequence");
        Variables.Items.Clear();
        void Group(string title, JsonNode? values)
        {
            var group = new TreeViewItem { Header = title, IsExpanded = true, Padding = new(3) };
            Variables.Items.Add(group);
            if (values is not JsonObject map) return;
            foreach (var pair in map)
            {
                var value = pair.Value?.ToString() ?? "null";
                var line = new StackPanel { Orientation = Orientation.Horizontal };
                line.Children.Add(new TextBlock { Text = pair.Key, Width = 95, ToolTip = pair.Key, TextTrimming = TextTrimming.CharacterEllipsis });
                line.Children.Add(new TextBlock { Text = value, ToolTip = value, Foreground = Brushes.Teal });
                group.Items.Add(new TreeViewItem { Header = line, Padding = new(2) });
            }
        }
        Group("Locals", seq["locals"]);
        Group("FileGlobals", document!["fileGlobals"]);
        var main = seq["main"] as JsonArray;
        RefreshSteps(main?.FirstOrDefault()?.AsObject());
    }

    void RefreshSteps(JsonObject? focus = null, string section = "Main")
    {
        Steps.Items.Clear();
        int count = 0;
        TreeViewItem? selection = null;
        foreach (var name in new[] { "Setup", "Main", "Cleanup" })
        {
            var list = Sequence![name] as JsonArray;
            var sectionTitle = new DockPanel();
            sectionTitle.Children.Add(new TextBlock { Text = $"{name}   ({list?.Count ?? 0})" });
            sectionTitle.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromRgb(223, 231, 238)), Margin = new(10,0,10,0) });
            var header = new TreeViewItem { Header = sectionTitle, IsExpanded = true, Tag = new Row(name, null),
                FontWeight = FontWeights.SemiBold, Foreground = Brushes.DarkSlateGray };
            Steps.Items.Add(header);
            if (name == section && focus == null) selection = header;
            if (list == null) continue;
            foreach (var node in list)
            {
                var step = node!.AsObject();
                var item = new TreeViewItem { Tag = new Row(name, step), FontWeight = FontWeights.Normal };
                UpdateRow(item, step);
                header.Items.Add(item);
                if (ReferenceEquals(step, focus)) selection = item;
                count++;
            }
        }
        Count = $"步骤数  {count}";
        UpdateSequenceRows();
        if (selection != null)
        {
            selection.IsSelected = true;
            selection.BringIntoView();
        }
        Updated?.Invoke();
    }

    static void UpdateRow(TreeViewItem item, JsonObject step)
    {
        var grid = new Grid();
        var details = step["limits"] is JsonObject limits
            ? $"{limits["low"]} … {limits["high"]} {limits["units"]}"
            : (step["moduleKey"] ?? step["target"] ?? step["postExpression"])?.ToString() ?? "";
        var cells = new[] { step["name"]?.ToString() ?? "", step["type"]?.ToString() ?? "", details };
        for (int i = 0; i < 3; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new(i == 0 ? 4 : 3, GridUnitType.Star) });
            var cell = new TextBlock { Text = cells[i], ToolTip = cells[i], TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new(i == 0 ? 27 : 0,0,5,0), Foreground = i == 1 ? Brushes.Teal : Brushes.Black };
            Grid.SetColumn(cell, i);
            grid.Children.Add(cell);
        }
        if (Enum.TryParse<StepType>(cells[1], true, out var kind))
        {
            var icon = StepIcon(kind);
            icon.HorizontalAlignment = HorizontalAlignment.Left;
            icon.Margin = new(6,0,0,0);
            grid.Children.Add(icon);
        }
        item.Header = grid;
        item.Opacity = step["enabled"]?.GetValue<bool>() == false ? .55 : 1;
    }

    void SelectStep(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        Properties.Children.Clear();
        EnabledSetting.Content = null;
        SettingsTitle.Text = "未选择步骤";
        if (Selected?.Step is not { } step || Steps.SelectedItem is not TreeViewItem item)
        {
            Properties.Children.Add(new TextBlock { Text = "双击步骤类型即可插入，选中步骤可编辑属性。", Foreground = Brushes.SlateGray });
            return;
        }
        SettingsTitle.Text = $"{step["type"]}    /    {step["id"]}";
        void Changed()
        {
            WriteDraft();
            UpdateRow(item, step);
        }
        void Field(string title, string key, int width = 185, JsonObject? limits = null)
        {
            var field = new StackPanel { Width = width, Margin = new(4,0,9,8) };
            field.Children.Add(new TextBlock { Text = title, Foreground = Brushes.SlateGray });
            var input = new TextBox { Text = (limits ?? step)[key]?.ToString() ?? "", Padding = new(5), Margin = new(0,3,0,0) };
            input.TextChanged += (_, _) =>
            {
                if (limits != null)
                {
                    if (double.TryParse(input.Text, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var number) && double.IsFinite(number))
                        limits[key] = number;
                    else if (input.Text.Length == 0) limits.Remove(key);
                    else limits[key] = input.Text;
                }
                else if (input.Text.Length == 0 && key != "name") step.Remove(key);
                else step[key] = input.Text;
                Changed();
            };
            field.Children.Add(input);
            Properties.Children.Add(field);
        }
        Field("步骤名称", "name", 215);
        if (step["type"]?.ToString() == "SequenceCall") Field("目标序列", "target");
        else if (step["type"]?.ToString() != "Statement")
        {
            var panel = new StackPanel { Width = 235, Margin = new(4,0,9,8) };
            panel.Children.Add(new TextBlock { Text = "模块", Foreground = Brushes.SlateGray });
            var module = new ComboBox { ItemsSource = station.Plugins.Keys, SelectedItem = step["moduleKey"]?.ToString(),
                Padding = new(5), Margin = new(0,3,0,0) };
            module.SelectionChanged += (_, _) =>
            {
                step["moduleKey"] = module.SelectedItem?.ToString();
                Changed();
            };
            panel.Children.Add(module);
            Properties.Children.Add(panel);
        }
        if (step["limits"] is JsonObject limits)
        {
            Field("下限", "low", 96, limits);
            Field("上限", "high", 96, limits);
        }
        Field("前置条件", "precondition", 215);
        Field("后置表达式", "postExpression", 320);
        var enabled = new CheckBox { Content = "启用步骤", IsChecked = step["enabled"]?.GetValue<bool>() ?? true };
        enabled.Click += (_, _) => { step["enabled"] = enabled.IsChecked == true; Changed(); };
        EnabledSetting.Content = enabled;
    }

    static TextBlock StepIcon(StepType kind)
    {
        var (icon, color) = kind switch
        {
            StepType.NumericLimit => ("\uE9D9", "#B35A18"),
            StepType.MultipleNumeric => ("\uE9D2", "#9A4680"),
            StepType.StringValue => ("\uE8D2", "#835BB6"),
            StepType.Action => ("\uE713", "#1471B6"),
            StepType.Statement => ("\uE943", "#167DA4"),
            StepType.SequenceCall => ("\uE8B5", "#357BC0"),
            _ => ("\uE73E", "#078156")
        };
        return new TextBlock { FontFamily = new("Segoe MDL2 Assets"), Text = icon, Width = 23,
            VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)new BrushConverter().ConvertFromString(color)! };
    }

    void BuildPalette()
    {
        TreeViewItem Folder(string name, bool expanded = true)
        {
            var folder = new TreeViewItem
            {
                Header = PaletteLabel(name, new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M0,1 H6 L8,3 H15 V12 H0 Z"),
                    Fill = Brushes.Goldenrod, Margin = new(0,0,6,0), VerticalAlignment = VerticalAlignment.Center
                }, true),
                IsExpanded = expanded, Padding = new(0,4,0,4)
            };
            Palette.Items.Add(folder);
            return folder;
        }

        void Step(ItemCollection items, string name, StepType? kind = null, string glyph = "\uE8A5", Brush? color = null,
            string? reason = null)
        {
            var label = kind.HasValue ? PaletteLabel(name, StepIcon(kind.Value)) :
                PaletteLabel(name, glyph, color ?? Brushes.SlateGray);
            var item = new TreeViewItem
            {
                Header = label, Padding = new(0,3,0,3), IsEnabled = kind.HasValue,
                ToolTip = kind.HasValue ? $"双击插入 {name}" : reason ?? $"{name} 尚未接入桌面执行器"
            };
            if (kind is StepType type)
                item.MouseDoubleClick += (_, e) => { e.Handled = true; Insert(type, name); };
            else
                ToolTipService.SetShowOnDisabled(item, true);
            items.Add(item);
        }

        var tests = Folder("Tests").Items;
        Step(tests, "Pass/Fail Test", StepType.PassFail);
        Step(tests, "Numeric Limit Test", StepType.NumericLimit);
        Step(tests, "Multiple Numeric Limit Test", StepType.MultipleNumeric);
        Step(tests, "String Value Test", StepType.StringValue);

        Step(Palette.Items, "Action", StepType.Action);
        Step(Palette.Items, "FTP Files", glyph: "\uE774", color: Brushes.SeaGreen);
        Step(Palette.Items, "Additional Results", glyph: "\uE8FD", color: Brushes.SeaGreen);
        Step(Palette.Items, "Sequence Call", StepType.SequenceCall);
        Step(Palette.Items, "Statement", StepType.Statement);
        Step(Palette.Items, "Property Loader", glyph: "\uE896", color: Brushes.SeaGreen);
        Step(Palette.Items, "Label", glyph: "\uE8EC", color: Brushes.SlateBlue);
        Step(Palette.Items, "Message Popup", glyph: "\uE8BD", color: Brushes.SeaGreen);
        Step(Palette.Items, "Call Executable", glyph: "\uE756", color: Brushes.SeaGreen);

        var flow = Folder("Flow Control").Items;
        void Flow(string name, string glyph) => Step(flow, name, glyph: glyph, color: Brushes.SaddleBrown);
        Flow("If", "\uE8AB");
        Flow("Else", "\uE7A7");
        Flow("Else If", "\uE8AB");
        Flow("For", "\uE895");
        Flow("For Each", "\uE8FD");
        Flow("While", "\uE72C");
        Flow("Do While", "\uE72B");
        Flow("Sweep Loop", "\uE8B1");
        Flow("Break", "\uE7A7");
        Flow("Continue", "\uE72A");
        Flow("Select", "\uE8BC");
        Flow("Case", "\uE76C");
        Flow("Goto", "\uE72A");
        Flow("End", "\uE71A");

        var sync = Folder("Synchronization").Items;
        Step(sync, "Lock", glyph: "\uE72E", color: Brushes.SeaGreen);
        Step(sync, "Rendezvous", glyph: "\uE716", color: Brushes.SeaGreen, reason: "汇合点需要 Batch 模式，桌面运行暂不支持");
        Step(sync, "Queue", glyph: "\uE8FD", color: Brushes.SeaGreen);
        Step(sync, "Notification", glyph: "\uEA8F", color: Brushes.SeaGreen);
        Step(sync, "Wait", glyph: "\uE916", color: Brushes.SeaGreen);
        Step(sync, "Batch Synchronization", glyph: "\uE895", color: Brushes.SeaGreen);

        var custom = Folder("User Defined Steps", expanded: false);
        custom.Items.Add(new TreeViewItem { Header = "暂无自定义步骤", IsEnabled = false, Padding = new(3) });
    }

    static StackPanel PaletteLabel(string name, string glyph, Brush color) =>
        PaletteLabel(name, new TextBlock
        {
            FontFamily = new("Segoe MDL2 Assets"), Text = glyph, Width = 21,
            Foreground = color, VerticalAlignment = VerticalAlignment.Center
        });

    static StackPanel PaletteLabel(string name, FrameworkElement icon, bool folder = false)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(icon);
        line.Children.Add(new TextBlock { Text = name, FontWeight = folder ? FontWeights.SemiBold : FontWeights.Normal });
        return line;
    }


    void Insert(StepType type, string name)
    {
        if (Selected is not { } row || Sequence is not { } seq) { Notify("请先检查源码并选择段"); return; }
        var step = new JsonObject(new JsonNodeOptions { PropertyNameCaseInsensitive = true })
        {
            ["name"] = name, ["id"] = Guid.NewGuid().ToString("N"), ["type"] = type.ToString()
        };
        if (type is StepType.NumericLimit or StepType.MultipleNumeric)
            step["limits"] = new JsonObject { ["low"] = 0, ["high"] = 1 };
        var list = (seq[row.Section] ??= new JsonArray()).AsArray();
        list.Insert(row.Step == null ? list.Count : list.IndexOf(row.Step) + 1, step);
        WriteDraft();
        RefreshSteps(step);
        Bottom.SelectedIndex = 0;
    }

    internal void ChangeOrder(int delta)
    {
        if (Selected is not { Step: { } step } row) { Notify("请先选择步骤"); return; }
        var list = step.Parent!.AsArray();
        int index = list.IndexOf(step);
        if (index + delta < 0 || index + delta >= list.Count) return;
        if (delta == 0 && MessageBox.Show(Window.GetWindow(Steps) ?? Application.Current.MainWindow, $"删除步骤 {step["name"]}？", "删除步骤", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        list.RemoveAt(index);
        if (delta != 0) list.Insert(index + delta, step);
        WriteDraft();
        RefreshSteps(delta == 0 ? null : step, row.Section);
    }

    static JsonObject EmptySequence(string name) =>
        new(new JsonNodeOptions { PropertyNameCaseInsensitive = true }) { ["name"] = name };

    internal void AddSequence()
    {
        if (document == null) { Notify("请先检查源码"); return; }
        int i = 1;
        while (AllSequences.Any(s => string.Equals(NameOf(s), $"Sequence{i}", StringComparison.OrdinalIgnoreCase))) i++;
        var input = new TextBox { Text = $"Sequence{i}", Padding = new(6), Margin = new(0,0,0,6) };
        input.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        Dialog("新建序列 · 同名回调将自动绑定", input, () => CreateSequence(input.Text.Trim()));
    }

    string? CreateSequence(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl)) return "请输入有效的序列名称";
        var list = document!["sequences"]!.AsArray();
        var id = SequenceCallbacks.Match(name);
        var existing = AllSequences.FirstOrDefault(s => id == CallbackId.MainSequence ? NameOf(s) == Entry :
            string.Equals(NameOf(s), name, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            if (id == null) return "已存在同名序列";
            Sequences.SelectedIndex = list.IndexOf(existing);
            Sequences.ScrollIntoView(Sequences.SelectedItem);
            Notify($"已定位到现有回调 {NameOf(existing)}");
            return null;
        }
        list.Add(EmptySequence(id?.ToString() ?? name));
        CommitList(list.Count - 1);
        if (id.HasValue) Notify($"已绑定 {id.Value.Category()} · {id}");
        return null;
    }

    internal void Check()
    {
        try
        {
            if (document == null) Preview();
            else
            {
                station.Check(Draft.Text);
                Notify(Analysis.Text = "结构、模块及表达式语法检查通过 · 未执行步骤");
            }
        }
        catch (Exception ex) { Notify(Analysis.Text = ex.Message); Bottom.SelectedIndex = 1; }
    }
}
