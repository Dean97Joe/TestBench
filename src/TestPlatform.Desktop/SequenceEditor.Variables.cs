using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TestPlatform;

public partial class SequenceEditor
{
    record VarNode(string Scope, string? Key);

    void ConnectVariableMenu()
    {
        Variables.PreviewMouseRightButtonDown += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source && FindParent<TreeViewItem>(source) is { } item)
            {
                item.IsSelected = true;
                item.Focus();
            }
        };
        Variables.MouseDoubleClick += (_, e) =>
        {
            if ((Variables.SelectedItem as TreeViewItem)?.Tag is VarNode { Key: not null } node)
            {
                e.Handled = true;
                EditVariableDialog(node.Scope, node.Key);
            }
        };
        var menu = new ContextMenu { MinWidth = 180, FontFamily = Variables.FontFamily, FontSize = 13 };
        Variables.ContextMenu = menu;
        Variables.ContextMenuOpening += (_, _) =>
        {
            menu.Items.Clear();
            var node = (Variables.SelectedItem as TreeViewItem)?.Tag as VarNode;
            var scope = node?.Scope ?? "Locals";
            var addItem = new MenuItem { Header = $"新建变量 ({scope})…", IsEnabled = document != null || scope == "StationGlobals" };
            addItem.Click += (_, _) => AddVariableDialog(scope);
            menu.Items.Add(addItem);

            var editItem = new MenuItem { Header = "编辑值…", IsEnabled = node?.Key != null };
            editItem.Click += (_, _) => { if (node?.Key != null) EditVariableDialog(node.Scope, node.Key); };
            menu.Items.Add(editItem);

            var delItem = new MenuItem { Header = "删除变量", IsEnabled = node?.Key != null };
            delItem.Click += (_, _) => { if (node?.Key != null) DeleteVariable(node.Scope, node.Key); };
            menu.Items.Add(delItem);
        };
    }

    static T? FindParent<T>(DependencyObject child) where T : DependencyObject
    {
        for (var cur = child; cur != null; cur = VisualTreeHelper.GetParent(cur))
            if (cur is T match) return match;
        return null;
    }

    void RefreshVariables()
    {
        Variables.Items.Clear();
        if (Sequence is not { } seq || document == null) return;

        void AddJsonGroup(string title, JsonNode? values)
        {
            var group = new TreeViewItem { Header = title, IsExpanded = true, Padding = new(3), Tag = new VarNode(title, null) };
            Variables.Items.Add(group);
            if (values is not JsonObject map) return;
            foreach (var pair in map)
                AddRow(group, title, pair.Key, pair.Value?.ToJsonString() ?? "null");
        }

        void AddStationGroup()
        {
            var group = new TreeViewItem { Header = "StationGlobals", IsExpanded = true, Padding = new(3), Tag = new VarNode("StationGlobals", null) };
            Variables.Items.Add(group);
            foreach (var pair in station.StationGlobals.Snapshot())
                AddRow(group, "StationGlobals", pair.Key, JsonSerializer.Serialize(pair.Value, SequenceJson.Options));
        }

        static void AddRow(TreeViewItem group, string scope, string key, string value)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            line.Children.Add(new TextBlock { Text = key, Width = 95, ToolTip = key, TextTrimming = TextTrimming.CharacterEllipsis });
            line.Children.Add(new TextBlock { Text = value, ToolTip = value, Foreground = Brushes.Teal });
            group.Items.Add(new TreeViewItem { Header = line, Padding = new(2), Tag = new VarNode(scope, key) });
        }

        AddJsonGroup("Locals", seq["locals"]);
        AddJsonGroup("FileGlobals", document["fileGlobals"]);
        AddStationGroup();
    }

    static (JsonNode? Node, object? Clr) ParseVariableValue(string type, string raw) => type switch
    {
        "Number" => double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d)
            ? (JsonValue.Create(d), d) : throw new InvalidDataException("请输入有效数字"),
        "Boolean" => bool.TryParse(raw, out var b)
            ? (JsonValue.Create(b), b) : throw new InvalidDataException("请输入 true 或 false"),
        "Array" => ParseArrayValue(raw),
        _ => (JsonValue.Create(raw), raw)
    };

    static (JsonNode? Node, object? Clr) ParseArrayValue(string raw)
    {
        var node = JsonNode.Parse(raw);
        if (node is not JsonArray arr) throw new InvalidDataException("请输入合法的 JSON 数组，例如 [1, 2, 3]");
        var clr = StationGlobalsStore.Normalize(JsonDocument.Parse(arr.ToJsonString()).RootElement);
        return (arr, clr);
    }

    void AddVariableDialog(string defaultScope)
    {
        var panel = new StackPanel();
        var scopeBox = new ComboBox { ItemsSource = new[] { "Locals", "FileGlobals", "StationGlobals" }, SelectedItem = defaultScope, Padding = new(5), Margin = new(0,0,0,8) };
        var nameBox = new TextBox { Text = "NewVar", Padding = new(5), Margin = new(0,0,0,8) };
        var typeBox = new ComboBox { ItemsSource = new[] { "Number", "String", "Boolean", "Array" }, SelectedIndex = 0, Padding = new(5), Margin = new(0,0,0,8) };
        var valBox = new TextBox { Text = "0", Padding = new(5), Margin = new(0,0,0,6) };
        typeBox.SelectionChanged += (_, _) => valBox.Text = typeBox.SelectedItem?.ToString() switch
        {
            "Number" => "0", "Boolean" => "false", "Array" => "[]", _ => ""
        };
        panel.Children.Add(new TextBlock { Text = "作用域", Foreground = Brushes.SlateGray });
        panel.Children.Add(scopeBox);
        panel.Children.Add(new TextBlock { Text = "变量名称", Foreground = Brushes.SlateGray });
        panel.Children.Add(nameBox);
        panel.Children.Add(new TextBlock { Text = "类型", Foreground = Brushes.SlateGray });
        panel.Children.Add(typeBox);
        panel.Children.Add(new TextBlock { Text = "初始值", Foreground = Brushes.SlateGray });
        panel.Children.Add(valBox);
        nameBox.Loaded += (_, _) => { nameBox.Focus(); nameBox.SelectAll(); };

        Dialog("新建变量", panel, () =>
        {
            var key = nameBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(key) || !char.IsLetter(key[0]) && key[0] != '_' || key.Any(c => !char.IsLetterOrDigit(c) && c != '_'))
                return "变量名需以字母或下划线开头，仅含字母、数字或下划线";
            try
            {
                var (node, clr) = ParseVariableValue(typeBox.SelectedItem?.ToString() ?? "String", valBox.Text);
                var scope = scopeBox.SelectedItem?.ToString() ?? "Locals";
                if (scope == "StationGlobals")
                {
                    station.StationGlobals.Set(key, clr);
                    RefreshVariables();
                    Notify($"已保存工作站变量 StationGlobals.{key}");
                    return null;
                }
                if (document == null || Sequence == null) return "请先检查源码";
                var map = scope == "Locals"
                    ? (Sequence["locals"] ??= new JsonObject()).AsObject()
                    : (document["fileGlobals"] ??= new JsonObject()).AsObject();
                map[key] = node;
                WriteDraft();
                RefreshVariables();
                Notify($"已添加 {scope}.{key}");
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        });
    }

    void EditVariableDialog(string scope, string key)
    {
        string currentText = "";
        string currentType = "String";
        if (scope == "StationGlobals")
        {
            var snap = station.StationGlobals.Snapshot();
            if (!snap.TryGetValue(key, out var val)) return;
            (currentType, currentText) = val switch
            {
                double d => ("Number", d.ToString(CultureInfo.InvariantCulture)),
                bool b => ("Boolean", b ? "true" : "false"),
                object?[] arr => ("Array", JsonSerializer.Serialize(arr, SequenceJson.Options)),
                _ => ("String", val?.ToString() ?? "")
            };
        }
        else
        {
            var map = scope == "Locals" ? Sequence?["locals"] as JsonObject : document?["fileGlobals"] as JsonObject;
            if (map == null || !map.TryGetPropertyValue(key, out var node)) return;
            if (node is JsonArray) { currentType = "Array"; currentText = node.ToJsonString(); }
            else if (node is JsonValue jv && jv.TryGetValue<double>(out var d)) { currentType = "Number"; currentText = d.ToString(CultureInfo.InvariantCulture); }
            else if (node is JsonValue jv2 && jv2.TryGetValue<bool>(out var b)) { currentType = "Boolean"; currentText = b ? "true" : "false"; }
            else { currentType = "String"; currentText = node?.ToString() ?? ""; }
        }

        var panel = new StackPanel();
        var typeBox = new ComboBox { ItemsSource = new[] { "Number", "String", "Boolean", "Array" }, SelectedItem = currentType, Padding = new(5), Margin = new(0,0,0,8) };
        var valBox = new TextBox { Text = currentText, Padding = new(5), Margin = new(0,0,0,6) };
        panel.Children.Add(new TextBlock { Text = "类型", Foreground = Brushes.SlateGray });
        panel.Children.Add(typeBox);
        panel.Children.Add(new TextBlock { Text = "值", Foreground = Brushes.SlateGray });
        panel.Children.Add(valBox);
        valBox.Loaded += (_, _) => { valBox.Focus(); valBox.SelectAll(); };

        Dialog($"编辑 {scope}.{key}", panel, () =>
        {
            try
            {
                var (node, clr) = ParseVariableValue(typeBox.SelectedItem?.ToString() ?? "String", valBox.Text);
                if (scope == "StationGlobals")
                {
                    station.StationGlobals.Set(key, clr);
                    RefreshVariables();
                    Notify($"已更新 StationGlobals.{key}");
                    return null;
                }
                var map = scope == "Locals" ? Sequence!["locals"]!.AsObject() : document!["fileGlobals"]!.AsObject();
                map[key] = node;
                WriteDraft();
                RefreshVariables();
                Notify($"已更新 {scope}.{key}");
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        });
    }

    void DeleteVariable(string scope, string key)
    {
        if (MessageBox.Show(DialogOwner, $"删除变量 {scope}.{key}？", "删除变量", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        if (scope == "StationGlobals")
        {
            station.StationGlobals.Remove(key);
            RefreshVariables();
            Notify($"已删除 StationGlobals.{key}");
            return;
        }
        var map = scope == "Locals" ? Sequence?["locals"] as JsonObject : document?["fileGlobals"] as JsonObject;
        if (map == null || !map.Remove(key)) return;
        WriteDraft();
        RefreshVariables();
        Notify($"已删除 {scope}.{key}");
    }
}
