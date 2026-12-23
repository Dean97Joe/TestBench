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

    void LoadDocument(JsonObject root)
    {
        document = root;
        Sequences.Items.Clear();
        foreach (var node in root["sequences"]!.AsArray())
        {
            var item = new ListBoxItem { Content = "▤  " + (node!["name"]?.ToString() ?? "MainSequence"), Tag = node };
            Sequences.Items.Add(item);
        }
        Sequences.SelectedIndex = 0;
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
        void Group(string title, params (string, StepType)[] entries)
        {
            var group = new TreeViewItem { Header = title, IsExpanded = true, Padding = new(3) };
            Palette.Items.Add(group);
            foreach (var (name, kind) in entries)
            {
                var line = new StackPanel { Orientation = Orientation.Horizontal };
                line.Children.Add(StepIcon(kind));
                line.Children.Add(new TextBlock { Text = name });
                var item = new TreeViewItem { Header = line, Padding = new(0,5,0,5) };
                item.MouseDoubleClick += (_, e) => { e.Handled = true; Insert(kind, name); };
                group.Items.Add(item);
            }
        }
        Group("测试", ("通过 / 失败", StepType.PassFail), ("数值限值", StepType.NumericLimit),
            ("多通道限值", StepType.MultipleNumeric), ("字符串测试", StepType.StringValue));
        Group("操作", ("动作", StepType.Action), ("调用序列", StepType.SequenceCall), ("表达式", StepType.Statement));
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

    internal void AddSequence()
    {
        if (document == null) { Notify("请先检查源码"); return; }
        var list = document["sequences"]!.AsArray();
        int i = 1;
        while (list.Any(n => n!["name"]?.ToString() == $"Sequence{i}")) i++;
        list.Add(new JsonObject(new JsonNodeOptions { PropertyNameCaseInsensitive = true }) { ["name"] = $"Sequence{i}" });
        WriteDraft();
        LoadDocument(document);
        Sequences.SelectedIndex = list.Count - 1;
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
