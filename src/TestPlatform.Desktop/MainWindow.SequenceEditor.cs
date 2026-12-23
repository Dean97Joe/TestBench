using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TestPlatform;

public partial class MainWindow
{
    static readonly JsonSerializerOptions Pretty = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    JsonObject? document;
    bool writing;
    record Row(string Section, JsonObject? Step);
    Row? Selected => (Steps.SelectedItem as ListBoxItem)?.Tag as Row;
    JsonObject? Sequence => (Sequences.SelectedItem as ListBoxItem)?.Tag as JsonObject;

    void DraftChanged()
    {
        FileLabel.Text = file + (Draft.Text == saved ? "" : " *");
        Analysis.Text = Info.Text = "草稿已修改，请检查后运行";
        if (writing) return;
        document = null;
        Sequences.Items.Clear();
        Steps.Items.Clear();
        Variables.Items.Clear();
        Properties.Children.Clear();
        CountLabel.Text = StepTitle.Text = "";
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
        Analysis.Text = Info.Text = "结构、模块及表达式语法检查通过 · 未执行步骤";
    }

    void LoadDocument(JsonObject root)
    {
        document = root;
        FileLabel.Text = file + (Draft.Text == saved ? "" : " *");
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
        StepTitle.Text = "步骤 · " + (seq["name"]?.ToString() ?? "MainSequence");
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
        RefreshSteps();
    }

    void RefreshSteps(JsonObject? focus = null, string section = "Main")
    {
        Steps.Items.Clear();
        int count = 0;
        ListBoxItem? selection = null;
        foreach (var name in new[] { "Setup", "Main", "Cleanup" })
        {
            var list = Sequence![name] as JsonArray;
            var header = new ListBoxItem { Content = $"—  {name}  ({list?.Count ?? 0})", Tag = new Row(name, null),
                FontWeight = FontWeights.SemiBold, Foreground = Brushes.DarkSlateGray };
            Steps.Items.Add(header);
            if (name == section && focus == null) selection = header;
            if (list == null) continue;
            foreach (var node in list)
            {
                var step = node!.AsObject();
                var item = new ListBoxItem { Tag = new Row(name, step) };
                UpdateRow(item, step);
                Steps.Items.Add(item);
                if (ReferenceEquals(step, focus)) selection = item;
                count++;
            }
        }
        CountLabel.Text = $"步骤数  {count}";
        Steps.SelectedItem = selection;
        if (selection != null) Steps.ScrollIntoView(selection);
    }

    static void UpdateRow(ListBoxItem item, JsonObject step)
    {
        var grid = new Grid();
        var details = step["limits"] is JsonObject limits
            ? $"{limits["low"]} … {limits["high"]} {limits["units"]}"
            : (step["moduleKey"] ?? step["target"] ?? step["postExpression"])?.ToString() ?? "";
        var cells = new[] { "    ▪  " + step["name"], step["type"]?.ToString() ?? "", details };
        for (int i = 0; i < 3; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new(i == 0 ? 4 : 3, GridUnitType.Star) });
            var cell = new TextBlock { Text = cells[i], ToolTip = cells[i], TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = i == 1 ? Brushes.Teal : Brushes.Black };
            Grid.SetColumn(cell, i);
            grid.Children.Add(cell);
        }
        item.Content = grid;
        item.Opacity = step["enabled"]?.GetValue<bool>() == false ? .55 : 1;
    }

    void SelectStep(object sender, SelectionChangedEventArgs e)
    {
        Properties.Children.Clear();
        SettingsTitle.Text = "步骤设置";
        if (Selected?.Step is not { } step || Steps.SelectedItem is not ListBoxItem item)
        {
            Properties.Children.Add(new TextBlock { Text = "未选择步骤。双击左侧步骤类型，插入到所选段。", Foreground = Brushes.SlateGray });
            return;
        }
        SettingsTitle.Text = $"步骤设置 · {step["type"]}    /    {step["id"]}";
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
        var enabled = new CheckBox { Content = "启用", IsChecked = step["enabled"]?.GetValue<bool>() ?? true, Margin = new(6,26,0,0) };
        enabled.Click += (_, _) => { step["enabled"] = enabled.IsChecked == true; Changed(); };
        Properties.Children.Add(enabled);
    }

    void BuildPalette()
    {
        void Group(string title, params (string, StepType)[] entries)
        {
            var group = new TreeViewItem { Header = title, IsExpanded = true, Padding = new(3) };
            Palette.Items.Add(group);
            foreach (var (name, kind) in entries)
            {
                var item = new TreeViewItem { Header = "▪  " + name, Padding = new(2,4,2,4), Foreground = Brushes.Teal };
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
        if (Selected is not { } row || Sequence is not { } seq) { Info.Text = "请先检查源码并选择段"; return; }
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

    void ChangeOrder(int delta)
    {
        if (Selected is not { Step: { } step } row) { Info.Text = "请先选择步骤"; return; }
        var list = step.Parent!.AsArray();
        int index = list.IndexOf(step);
        if (index + delta < 0 || index + delta >= list.Count) return;
        if (delta == 0 && MessageBox.Show(this, $"删除步骤 {step["name"]}？", "删除步骤", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        list.RemoveAt(index);
        if (delta != 0) list.Insert(index + delta, step);
        WriteDraft();
        RefreshSteps(delta == 0 ? null : step, row.Section);
    }

    void NewFile(object sender, RoutedEventArgs e)
    {
        if (!Discard()) return;
        file = "Untitled.seq.json";
        saved = "";
        LoadDocument(JsonNode.Parse("""{"schemaVersion":"1.0","name":"Untitled","sequences":[{"name":"MainSequence","setup":[],"main":[],"cleanup":[]}]}""",
            new JsonNodeOptions { PropertyNameCaseInsensitive = true })!.AsObject());
        WriteDraft();
        Bottom.SelectedIndex = 0;
    }

    void AddSequence(object sender, RoutedEventArgs e)
    {
        if (document == null) { Info.Text = "请先检查源码"; return; }
        var list = document["sequences"]!.AsArray();
        int i = 1;
        while (list.Any(n => n!["name"]?.ToString() == $"Sequence{i}")) i++;
        list.Add(new JsonObject(new JsonNodeOptions { PropertyNameCaseInsensitive = true }) { ["name"] = $"Sequence{i}" });
        WriteDraft();
        LoadDocument(document);
        Sequences.SelectedIndex = list.Count - 1;
    }

    void MoveUp(object sender, RoutedEventArgs e) => ChangeOrder(-1);
    void MoveDown(object sender, RoutedEventArgs e) => ChangeOrder(1);
    void RemoveStep(object sender, RoutedEventArgs e) => ChangeOrder(0);
    void GoBoard(object sender, RoutedEventArgs e) => Board.IsChecked = true;
    void CloseWindow(object sender, RoutedEventArgs e) => Close();
    void ShowSettings(object sender, RoutedEventArgs e) => Bottom.SelectedIndex = 0;
    void ShowSource(object sender, RoutedEventArgs e) => Bottom.SelectedIndex = 2;
    void Check(object sender, RoutedEventArgs e)
    {
        try { Preview(); }
        catch (Exception ex) { Analysis.Text = Info.Text = ex.Message; }
    }
    void Analyze(object sender, RoutedEventArgs e) => Bottom.SelectedIndex = 1;
    void Help(object sender, RoutedEventArgs e) => MessageBox.Show(this,
        "选中段或步骤，双击左侧类型插入。底部编辑基本设置，输入映射请在 JSON 源码中修改。\n修改源码后点击 ✓ 检查。工位看板始终从 MainSequence 开始。", "序列编辑器");
}
