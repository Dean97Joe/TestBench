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
        ConnectVariableMenu();
        ConnectStepMenu();
        Modules.ItemsSource = station.Plugins.Keys;
        PathName = path;
        file = path == null ? $"未命名 {untitled}.gkproj" : System.IO.Path.GetFileName(path);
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
        RefreshVariables();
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
            var entries = list.Select(n =>
            {
                var st = n!.AsObject();
                var t = Enum.TryParse<StepType>(st["type"]?.ToString(), true, out var parsed) ? parsed : StepType.Action;
                FlowKind? fk = st["flow"]?["kind"]?.ToString() is string ks && Enum.TryParse<FlowKind>(ks, true, out var pfk) ? pfk : null;
                return (t, fk);
            }).ToList();
            var depths = FlowGraph.ComputeDepths(entries);
            for (int idx = 0; idx < list.Count; idx++)
            {
                var step = list[idx]!.AsObject();
                var item = new TreeViewItem { Tag = new Row(name, step), FontWeight = FontWeights.Normal };
                UpdateRow(item, step, depths[idx], list);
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

    static string FlowSummary(JsonObject step, FlowKind kind, JsonArray? sectionSteps)
    {
        var flow = step["flow"] as JsonObject;
        return kind switch
        {
            FlowKind.If or FlowKind.ElseIf or FlowKind.While or FlowKind.DoWhile or FlowKind.Select =>
                flow?["condition"]?.ToString() ?? "",
            FlowKind.Case => flow?["isDefault"]?.GetValue<bool>() == true ? "Default" : flow?["condition"]?.ToString() ?? "",
            FlowKind.For => string.Join("; ", new[] { flow?["initExpression"]?.ToString(), flow?["condition"]?.ToString(), flow?["incrementExpression"]?.ToString() }.Where(x => !string.IsNullOrWhiteSpace(x))),
            FlowKind.ForEach => $"{flow?["itemVariable"]} in {flow?["collectionExpression"]}",
            FlowKind.SweepLoop => $"{flow?["variable"]}: {flow?["startExpression"]} .. {flow?["stopExpression"]} ({flow?["stepExpression"]})",
            FlowKind.Goto => FormatGotoTarget(step["target"]?.ToString(), sectionSteps),
            _ => ""
        };
    }

    static string FormatGotoTarget(string? targetId, JsonArray? sectionSteps)
    {
        if (string.IsNullOrWhiteSpace(targetId)) return "";
        var target = sectionSteps?.OfType<JsonObject>().FirstOrDefault(s => s["id"]?.ToString() == targetId);
        return target == null ? $"-> {targetId}" : $"-> {target["name"]}";
    }

    void UpdateRow(TreeViewItem item, JsonObject step, int depth = 0, JsonArray? sectionSteps = null)
    {
        var grid = new Grid();
        var typeText = step["type"]?.ToString() ?? "";
        bool hasType = Enum.TryParse<StepType>(typeText, true, out var kind);
        FlowKind? flowKind = hasType && kind == StepType.FlowControl
            && step["flow"]?["kind"]?.ToString() is string fk && Enum.TryParse<FlowKind>(fk, true, out var parsedFk)
            ? parsedFk : null;
        var details = flowKind.HasValue
            ? FlowSummary(step, flowKind.Value, sectionSteps)
            : hasType && kind == StepType.Label
                ? ""
                : step["limits"] is JsonObject limits
                    ? $"{limits["low"]} … {limits["high"]} {limits["units"]}"
                    : (step["moduleKey"] ?? step["target"] ?? step["postExpression"])?.ToString() ?? "";
        var displayType = flowKind.HasValue ? $"Flow: {flowKind.Value}" : typeText;
        var runMode = step["runMode"]?.ToString();
        var nameText = step["name"]?.ToString() ?? "";
        if (!string.IsNullOrEmpty(runMode) && runMode != "Normal")
            nameText = $"[{runMode}] {nameText}";
        var cells = new[] { nameText, displayType, details };
        int indent = Math.Max(0, depth) * 18;
        for (int i = 0; i < 3; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new(i == 0 ? 4 : 3, GridUnitType.Star) });
            var cell = new TextBlock { Text = cells[i], ToolTip = cells[i], TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new(i == 0 ? 27 + indent : 0,0,5,0),
                Foreground = i == 1 ? (flowKind.HasValue ? Brushes.SaddleBrown : Brushes.Teal)
                    : i == 0 && runMode == "ForcePass" ? Brushes.SeaGreen
                    : i == 0 && runMode == "ForceFail" ? Brushes.Firebrick
                    : Brushes.Black };
            Grid.SetColumn(cell, i);
            grid.Children.Add(cell);
        }
        if (hasType)
        {
            var icon = flowKind.HasValue ? FlowIcon(flowKind.Value) : StepIcon(kind);
            icon.HorizontalAlignment = HorizontalAlignment.Left;
            icon.Margin = new(6 + indent,0,0,0);
            grid.Children.Add(icon);
        }
        var stepId = step["id"]?.ToString() ?? "";
        if (Breakpoints.Contains(stepId))
        {
            var bp = new TextBlock
            {
                Text = "●", Foreground = Brushes.Firebrick, FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                Margin = new(Math.Max(0, indent - 6), 0, 0, 0), ToolTip = "断点 (F9)"
            };
            grid.Children.Add(bp);
        }
        item.Header = grid;
        item.Opacity = step["enabled"]?.GetValue<bool>() == false || runMode == "Skip" ? .55 : 1;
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
        var sectionSteps = step.Parent as JsonArray;
        int currentDepth = 0;
        if (sectionSteps != null)
        {
            var entries = sectionSteps.Select(n =>
            {
                var st = n!.AsObject();
                var t = Enum.TryParse<StepType>(st["type"]?.ToString(), true, out var parsed) ? parsed : StepType.Action;
                FlowKind? fk = st["flow"]?["kind"]?.ToString() is string ks && Enum.TryParse<FlowKind>(ks, true, out var pfk) ? pfk : null;
                return (t, fk);
            }).ToList();
            int idx = sectionSteps.IndexOf(step);
            if (idx >= 0) currentDepth = FlowGraph.ComputeDepths(entries)[idx];
        }
        var typeName = step["type"]?.ToString() ?? "";
        FlowKind? flowKind = typeName == "FlowControl"
            && step["flow"]?["kind"]?.ToString() is string fkStr && Enum.TryParse<FlowKind>(fkStr, true, out var parsedKind)
            ? parsedKind : null;
        SettingsTitle.Text = flowKind.HasValue
            ? $"FlowControl ({flowKind.Value})    /    {step["id"]}"
            : $"{typeName}    /    {step["id"]}";
        void Changed()
        {
            WriteDraft();
            UpdateRow(item, step, currentDepth, sectionSteps);
        }
        void Field(string title, string key, int width = 185, JsonObject? targetObj = null, bool isDouble = false, bool isInt = false)
        {
            var field = new StackPanel { Width = width, Margin = new(4,0,9,8) };
            field.Children.Add(new TextBlock { Text = title, Foreground = Brushes.SlateGray });
            var input = new TextBox { Text = (targetObj ?? step)[key]?.ToString() ?? "", Padding = new(5), Margin = new(0,3,0,0) };
            input.TextChanged += (_, _) =>
            {
                var container = targetObj ?? step;
                if (isDouble)
                {
                    if (double.TryParse(input.Text, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var number) && double.IsFinite(number))
                        container[key] = number;
                    else if (input.Text.Length == 0) container.Remove(key);
                    else container[key] = input.Text;
                }
                else if (isInt)
                {
                    if (int.TryParse(input.Text, System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture, out var number))
                        container[key] = number;
                    else if (input.Text.Length == 0) container.Remove(key);
                    else container[key] = input.Text;
                }
                else if (input.Text.Length == 0 && key != "name") container.Remove(key);
                else container[key] = input.Text;
                Changed();
            };
            field.Children.Add(input);
            Properties.Children.Add(field);
        }
        Field("步骤名称", "name", 215);
        if (flowKind.HasValue)
        {
            var flowObj = (step["flow"] ??= new JsonObject(new JsonNodeOptions { PropertyNameCaseInsensitive = true }) { ["kind"] = flowKind.Value.ToString() }).AsObject();
            switch (flowKind.Value)
            {
                case FlowKind.If:
                case FlowKind.ElseIf:
                case FlowKind.While:
                case FlowKind.DoWhile:
                    Field("条件表达式", "condition", 280, flowObj);
                    if (flowKind.Value is FlowKind.While or FlowKind.DoWhile)
                        Field("最大迭代次数", "maxIterations", 120, flowObj, isInt: true);
                    break;
                case FlowKind.Select:
                    Field("判断表达式", "condition", 280, flowObj);
                    break;
                case FlowKind.Case:
                {
                    var condPanel = new StackPanel { Width = 240, Margin = new(4,0,9,8) };
                    condPanel.Children.Add(new TextBlock { Text = "匹配值表达式", Foreground = Brushes.SlateGray });
                    var condInput = new TextBox
                    {
                        Text = flowObj["condition"]?.ToString() ?? "",
                        Padding = new(5), Margin = new(0,3,0,0),
                        IsEnabled = flowObj["isDefault"]?.GetValue<bool>() != true
                    };
                    condInput.TextChanged += (_, _) =>
                    {
                        if (condInput.Text.Length == 0) flowObj.Remove("condition");
                        else flowObj["condition"] = condInput.Text;
                        Changed();
                    };
                    condPanel.Children.Add(condInput);
                    Properties.Children.Add(condPanel);

                    var defPanel = new StackPanel { Width = 140, Margin = new(4,0,9,8), VerticalAlignment = VerticalAlignment.Bottom };
                    var defCheck = new CheckBox
                    {
                        Content = "默认分支 (Default)",
                        IsChecked = flowObj["isDefault"]?.GetValue<bool>() == true,
                        Margin = new(0, 0, 0, 6)
                    };
                    defCheck.Click += (_, _) =>
                    {
                        bool isDef = defCheck.IsChecked == true;
                        if (isDef) { flowObj["isDefault"] = true; flowObj.Remove("condition"); }
                        else { flowObj.Remove("isDefault"); if (!string.IsNullOrEmpty(condInput.Text)) flowObj["condition"] = condInput.Text; }
                        condInput.IsEnabled = !isDef;
                        Changed();
                    };
                    defPanel.Children.Add(defCheck);
                    Properties.Children.Add(defPanel);
                    break;
                }
                case FlowKind.For:
                    Field("初始化语句", "initExpression", 220, flowObj);
                    Field("条件表达式", "condition", 220, flowObj);
                    Field("步进语句", "incrementExpression", 220, flowObj);
                    Field("最大迭代次数", "maxIterations", 120, flowObj, isInt: true);
                    break;
                case FlowKind.ForEach:
                    Field("集合表达式", "collectionExpression", 220, flowObj);
                    Field("元素变量", "itemVariable", 185, flowObj);
                    Field("索引变量(可选)", "indexVariable", 185, flowObj);
                    Field("最大迭代次数", "maxIterations", 120, flowObj, isInt: true);
                    break;
                case FlowKind.SweepLoop:
                    Field("扫描变量", "variable", 185, flowObj);
                    Field("起始值", "startExpression", 110, flowObj);
                    Field("终止值", "stopExpression", 110, flowObj);
                    Field("步长", "stepExpression", 110, flowObj);
                    Field("最大迭代次数", "maxIterations", 120, flowObj, isInt: true);
                    break;
                case FlowKind.Goto:
                {
                    var panel = new StackPanel { Width = 260, Margin = new(4,0,9,8) };
                    panel.Children.Add(new TextBlock { Text = "目标步骤", Foreground = Brushes.SlateGray });
                    var selfId = step["id"]?.ToString();
                    var targets = (sectionSteps?.OfType<JsonObject>() ?? [])
                        .Where(s => s["id"]?.ToString() != selfId)
                        .Select(s => new
                        {
                            Id = s["id"]?.ToString() ?? "",
                            Label = (s["type"]?.ToString() == "Label" ? "[Label] " : "") + $"{s["name"]} ({s["id"]})"
                        })
                        .ToList();
                    var combo = new ComboBox
                    {
                        ItemsSource = targets,
                        DisplayMemberPath = "Label",
                        SelectedValuePath = "Id",
                        SelectedValue = step["target"]?.ToString(),
                        Padding = new(5), Margin = new(0,3,0,0)
                    };
                    combo.SelectionChanged += (_, _) =>
                    {
                        if (combo.SelectedValue is string targetId) step["target"] = targetId;
                        else step.Remove("target");
                        Changed();
                    };
                    panel.Children.Add(combo);
                    Properties.Children.Add(panel);
                    Field("最大跳转次数", "maxIterations", 120, flowObj, isInt: true);
                    break;
                }
            }
        }
        else if (typeName == "SequenceCall") Field("目标序列", "target");
        else if (typeName is "SyncBarrier" or "Notification" or "Queue") Field("目标名称", "target");
        else if (typeName is not ("Statement" or "Label" or "Wait" or "MessagePopup"))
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
            Field("下限", "low", 96, limits, isDouble: true);
            Field("上限", "high", 96, limits, isDouble: true);
        }
        // Run Mode
        {
            var modePanel = new StackPanel { Width = 135, Margin = new(4,0,9,8) };
            modePanel.Children.Add(new TextBlock { Text = "运行模式", Foreground = Brushes.SlateGray });
            var modes = flowKind.HasValue && FlowGraph.IsStructuralMidOrEnd(flowKind.Value)
                ? new[] { "Normal", "ForcePass", "ForceFail" }
                : new[] { "Normal", "Skip", "ForcePass", "ForceFail" };
            var modeBox = new ComboBox { ItemsSource = modes, SelectedItem = step["runMode"]?.ToString() ?? "Normal", Padding = new(5), Margin = new(0,3,0,0) };
            modeBox.SelectionChanged += (_, _) =>
            {
                var sel = modeBox.SelectedItem?.ToString();
                if (string.IsNullOrEmpty(sel) || sel == "Normal") step.Remove("runMode");
                else step["runMode"] = sel;
                Changed();
            };
            modePanel.Children.Add(modeBox);
            Properties.Children.Add(modePanel);
        }
        if (!flowKind.HasValue && typeName != "Label")
        {
            // OnFail + conditional target
            var failPanel = new StackPanel { Width = 140, Margin = new(4,0,9,8) };
            failPanel.Children.Add(new TextBlock { Text = "失败后动作", Foreground = Brushes.SlateGray });
            var failBox = new ComboBox { ItemsSource = new[] { "NextStep", "GotoCleanup", "Terminate", "GotoStep" }, SelectedItem = step["onFail"]?.ToString() ?? "NextStep", Padding = new(5), Margin = new(0,3,0,0) };
            var targetPanel = new StackPanel { Width = 220, Margin = new(4,0,9,8), Visibility = step["onFail"]?.ToString() == "GotoStep" ? Visibility.Visible : Visibility.Collapsed };
            targetPanel.Children.Add(new TextBlock { Text = "失败跳转目标", Foreground = Brushes.SlateGray });
            int curIdx = sectionSteps?.IndexOf(step) ?? -1;
            var laterTargets = (sectionSteps?.OfType<JsonObject>() ?? [])
                .Skip(curIdx + 1)
                .Select(s => new { Id = s["id"]?.ToString() ?? "", Label = $"{s["name"]} ({s["id"]})" })
                .ToList();
            var targetBox = new ComboBox { ItemsSource = laterTargets, DisplayMemberPath = "Label", SelectedValuePath = "Id", SelectedValue = step["onFailTargetStepId"]?.ToString(), Padding = new(5), Margin = new(0,3,0,0) };
            targetBox.SelectionChanged += (_, _) =>
            {
                if (targetBox.SelectedValue is string tid) step["onFailTargetStepId"] = tid;
                else step.Remove("onFailTargetStepId");
                Changed();
            };
            targetPanel.Children.Add(targetBox);
            failBox.SelectionChanged += (_, _) =>
            {
                var sel = failBox.SelectedItem?.ToString() ?? "NextStep";
                if (sel == "NextStep") { step.Remove("onFail"); step.Remove("onFailTargetStepId"); }
                else step["onFail"] = sel;
                targetPanel.Visibility = sel == "GotoStep" ? Visibility.Visible : Visibility.Collapsed;
                Changed();
            };
            failPanel.Children.Add(failBox);
            Properties.Children.Add(failPanel);
            Properties.Children.Add(targetPanel);

            Field("重试次数", "retryCount", 88, isInt: true);
            Field("超时 (ms)", "timeoutMs", 105, isInt: true);
            if (typeName is not ("SequenceCall" or "SyncBarrier"))
                Field("共享锁名", "lockName", 140);
        }
        Field("前置条件", "precondition", 215);
        Field("前置表达式", "preExpression", 215);
        Field("后置表达式", "postExpression", 260);
        if (!flowKind.HasValue && typeName != "Label")
            Field("状态表达式", "statusExpression", 215);
        if (!flowKind.HasValue && typeName is not ("Statement" or "Label" or "SyncBarrier"))
            AddMapEditor("输入参数 (Inputs)", "inputs", step, Changed, parseTyped: true);
        if (!flowKind.HasValue && typeName is not ("Statement" or "Label" or "SyncBarrier"))
            AddMapEditor("输出映射 (OutputMappings)", "outputMappings", step, Changed, parseTyped: false);
        var enabled = new CheckBox { Content = "启用步骤", IsChecked = step["enabled"]?.GetValue<bool>() ?? true, VerticalAlignment = VerticalAlignment.Center };
        if (flowKind.HasValue && FlowGraph.IsStructuralMidOrEnd(flowKind.Value))
        {
            enabled.IsEnabled = false;
            enabled.ToolTip = "结构步骤不允许单独禁用";
            ToolTipService.SetShowOnDisabled(enabled, true);
        }
        enabled.Click += (_, _) => { step["enabled"] = enabled.IsChecked == true; Changed(); };

        bool defaultShow = !flowKind.HasValue && typeName is "SequenceCall" or "NumericLimit" or "MultipleNumeric" or "StringValue" or "PassFail";
        var showInPanel = new CheckBox
        {
            Content = "显示在运行面板中",
            Margin = new(14, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsChecked = flowKind.HasValue ? false : (step["showInRunPanel"]?.GetValue<bool>() ?? defaultShow)
        };
        if (flowKind.HasValue)
        {
            showInPanel.IsEnabled = false;
            showInPanel.ToolTip = "FlowControl 步骤不可显示在运行面板";
            ToolTipService.SetShowOnDisabled(showInPanel, true);
        }
        showInPanel.Click += (_, _) =>
        {
            bool val = showInPanel.IsChecked == true;
            if (val == defaultShow) step.Remove("showInRunPanel");
            else step["showInRunPanel"] = val;
            Changed();
        };
        var flagsPanel = new StackPanel { Orientation = Orientation.Horizontal };
        flagsPanel.Children.Add(enabled);
        flagsPanel.Children.Add(showInPanel);
        EnabledSetting.Content = flagsPanel;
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
            StepType.Label => ("\uE8EC", "#6A5ACD"),
            StepType.Wait => ("\uE916", "#2E8B57"),
            StepType.MessagePopup => ("\uE8BD", "#2E8B57"),
            StepType.Notification => ("\uEA8F", "#2E8B57"),
            StepType.Queue => ("\uE8FD", "#2E8B57"),
            StepType.SyncBarrier => ("\uE716", "#2E8B57"),
            StepType.FlowControl => ("\uE8AB", "#8B4513"),
            _ => ("\uE73E", "#078156")
        };
        return new TextBlock { FontFamily = new("Segoe MDL2 Assets"), Text = icon, Width = 23,
            VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)new BrushConverter().ConvertFromString(color)! };
    }

    static TextBlock FlowIcon(FlowKind kind)
    {
        var glyph = kind switch
        {
            FlowKind.If or FlowKind.ElseIf => "\uE8AB",
            FlowKind.Else or FlowKind.Break => "\uE7A7",
            FlowKind.For => "\uE895",
            FlowKind.ForEach => "\uE8FD",
            FlowKind.While => "\uE72C",
            FlowKind.DoWhile => "\uE72B",
            FlowKind.SweepLoop => "\uE8B1",
            FlowKind.Continue or FlowKind.Goto => "\uE72A",
            FlowKind.Select => "\uE8BC",
            FlowKind.Case => "\uE76C",
            FlowKind.End => "\uE71A",
            _ => "\uE8AB"
        };
        return new TextBlock { FontFamily = new("Segoe MDL2 Assets"), Text = glyph, Width = 23,
            VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.SaddleBrown };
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
        Step(Palette.Items, "Label", StepType.Label);
        Step(Palette.Items, "Message Popup", StepType.MessagePopup);
        Step(Palette.Items, "Call Executable", glyph: "\uE756", color: Brushes.SeaGreen);

        var flow = Folder("Flow Control").Items;
        void Flow(string name, FlowKind kind)
        {
            var item = new TreeViewItem
            {
                Header = PaletteLabel(name, FlowIcon(kind)), Padding = new(0,3,0,3),
                ToolTip = $"双击插入 {name}"
            };
            item.MouseDoubleClick += (_, e) => { e.Handled = true; InsertFlow(kind, name); };
            flow.Add(item);
        }
        Flow("If", FlowKind.If);
        Flow("Else", FlowKind.Else);
        Flow("Else If", FlowKind.ElseIf);
        Flow("For", FlowKind.For);
        Flow("For Each", FlowKind.ForEach);
        Flow("While", FlowKind.While);
        Flow("Do While", FlowKind.DoWhile);
        Flow("Sweep Loop", FlowKind.SweepLoop);
        Flow("Break", FlowKind.Break);
        Flow("Continue", FlowKind.Continue);
        Flow("Select", FlowKind.Select);
        Flow("Case", FlowKind.Case);
        Flow("Goto", FlowKind.Goto);
        Flow("End", FlowKind.End);

        var sync = Folder("Synchronization").Items;
        Step(sync, "Lock", glyph: "\uE72E", color: Brushes.SeaGreen, reason: "请在步骤属性中配置“共享锁名 (LockName)”");
        Step(sync, "Rendezvous", StepType.SyncBarrier);
        Step(sync, "Queue", StepType.Queue);
        Step(sync, "Notification", StepType.Notification);
        Step(sync, "Wait", StepType.Wait);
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
        else if (type == StepType.Wait)
            step["inputs"] = new JsonObject { ["DurationMs"] = 500 };
        else if (type == StepType.MessagePopup)
            step["inputs"] = new JsonObject { ["Title"] = "提示", ["Message"] = "请确认操作", ["Buttons"] = new JsonArray("OK") };
        else if (type == StepType.SyncBarrier)
            step["target"] = "Barrier1";
        else if (type == StepType.Notification)
        {
            step["target"] = "Signal1";
            step["inputs"] = new JsonObject { ["Operation"] = "Set" };
        }
        else if (type == StepType.Queue)
        {
            step["target"] = "Queue1";
            step["inputs"] = new JsonObject { ["Operation"] = "Enqueue", ["Value"] = "" };
        }
        var list = (seq[row.Section] ??= new JsonArray()).AsArray();
        list.Insert(row.Step == null ? list.Count : list.IndexOf(row.Step) + 1, step);
        WriteDraft();
        RefreshSteps(step);
        Bottom.SelectedIndex = 0;
    }

    static JsonObject CreateFlowStep(FlowKind kind, string name)
    {
        var flowObj = new JsonObject(new JsonNodeOptions { PropertyNameCaseInsensitive = true })
        {
            ["kind"] = kind.ToString()
        };
        switch (kind)
        {
            case FlowKind.If:
            case FlowKind.ElseIf:
            case FlowKind.While:
            case FlowKind.DoWhile:
                flowObj["condition"] = "true";
                break;
            case FlowKind.Select:
            case FlowKind.Case:
                flowObj["condition"] = "0";
                break;
            case FlowKind.For:
                flowObj["condition"] = "false";
                break;
            case FlowKind.SweepLoop:
                flowObj["startExpression"] = "0";
                flowObj["stopExpression"] = "1";
                flowObj["stepExpression"] = "1";
                break;
        }
        return new JsonObject(new JsonNodeOptions { PropertyNameCaseInsensitive = true })
        {
            ["name"] = name,
            ["id"] = Guid.NewGuid().ToString("N"),
            ["type"] = StepType.FlowControl.ToString(),
            ["flow"] = flowObj
        };
    }

    void InsertFlow(FlowKind kind, string name)
    {
        if (Selected is not { } row || Sequence is not { } seq) { Notify("请先检查源码并选择段"); return; }
        var step = CreateFlowStep(kind, name);
        var list = (seq[row.Section] ??= new JsonArray()).AsArray();
        int pos = row.Step == null ? list.Count : list.IndexOf(row.Step) + 1;
        list.Insert(pos, step);
        if (kind == FlowKind.Select)
        {
            list.Insert(pos + 1, CreateFlowStep(FlowKind.Case, "Case"));
            list.Insert(pos + 2, CreateFlowStep(FlowKind.End, "End"));
        }
        else if (FlowGraph.IsBlockOpener(kind))
        {
            list.Insert(pos + 1, CreateFlowStep(FlowKind.End, "End"));
        }
        WriteDraft();
        RefreshSteps(step, row.Section);
        Bottom.SelectedIndex = 0;
    }

    internal void ChangeOrder(int delta)
    {
        if (Selected is not { Step: { } step } row) { Notify("请先选择步骤"); return; }
        var list = step.Parent!.AsArray();
        int index = list.IndexOf(step);
        if (index + delta < 0 || index + delta >= list.Count) return;
        if (delta == 0)
        {
            var id = step["id"]?.ToString();
            bool referenced = !string.IsNullOrEmpty(id) && list.OfType<JsonObject>().Any(s =>
                s != step && (s["target"]?.ToString() == id || s["onFailTargetStepId"]?.ToString() == id));
            var prompt = referenced
                ? $"步骤 {step["name"]} 正被本段跳转引用，仍要删除吗？"
                : $"删除步骤 {step["name"]}？";
            if (MessageBox.Show(Window.GetWindow(Steps) ?? Application.Current.MainWindow, prompt, "删除步骤", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        }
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
