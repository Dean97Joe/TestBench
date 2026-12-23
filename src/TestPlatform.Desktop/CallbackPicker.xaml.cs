using System.Windows;

namespace TestPlatform;

internal sealed class CallbackChoice(CallbackId id, bool selected, string? reason)
{
    public CallbackId Id => id;
    public string Name => id.ToString();
    public string Category => id.Category();
    public bool Selected { get; set; } = selected;
    public bool Editable => reason == null;
    public string? Reason => reason;
}

public partial class CallbackPicker : Window
{
    internal CallbackPicker(string caption, CallbackChoice[] rows)
    {
        InitializeComponent();
        Title = $"选择序列文件回调 · {caption}";
        Choices.ItemsSource = rows;
    }

    void Accept(object sender, RoutedEventArgs e) => DialogResult = true;
    void Help(object sender, RoutedEventArgs e) => MessageBox.Show(this,
        "Engine Callback 随运行快照加载、步骤执行及结果事件触发。Model Callback 随每个工位的测试流程触发。\n\n勾选后在序列列表中编辑步骤。取消勾选会移除对应序列，有内容时需确认。文件打开和结构检查不运行回调。",
        "序列文件回调");
}
