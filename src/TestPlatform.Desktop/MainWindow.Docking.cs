using AvalonDock.Layout;
using AvalonDock.Themes;
using System.Windows;
using System.Windows.Controls;

namespace TestPlatform;

public partial class MainWindow
{
    static LayoutAnchorable Pane(string name) => new()
    {
        Title = name, ContentId = name, CanClose = false, CanDockAsTabbedDocument = false,
        Content = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch },
        FloatingWidth = 460, FloatingHeight = 360
    };

    readonly LayoutAnchorable types = Pane("步骤类型");
    readonly LayoutAnchorable sequences = Pane("序列列表");
    readonly LayoutAnchorable stepTree = Pane("步骤树");
    readonly LayoutAnchorable variables = Pane("变量树");
    readonly LayoutAnchorable properties = Pane("步骤属性");

    void InitializeDocks()
    {
        DockHost.Theme = new Vs2013LightTheme();
        DockHost.LayoutFloatingWindowControlCreated += (_, e) =>
            FloatingPaneBounds.Attach(this, DockHost, e.LayoutFloatingWindowControl);
        ArrangePanes();
        foreach (var pane in Panes) AddViewMenu(pane);
        Views.Items.Add(new Separator());
        var reset = new MenuItem { Header = "恢复默认布局" };
        reset.Click += (_, _) => ResetLayout();
        Views.Items.Add(reset);
    }

    LayoutAnchorable[] Panes => [types, sequences, stepTree, variables, properties];

    void ResetLayout()
    {
        foreach (var pane in Panes)
        {
            SetLocked(pane, false);
            Reveal(pane);
            if (pane.IsFloating) pane.Dock();
        }
        foreach (var pane in Panes) pane.Parent.RemoveChild(pane);
        ArrangePanes();
    }

    void ArrangePanes()
    {
        var upper = new LayoutPanel { DockHeight = new(70, GridUnitType.Star), Orientation = Orientation.Horizontal };
        upper.Children.Add(new LayoutAnchorablePane(types) { DockMinWidth = 205, DockWidth = new(20, GridUnitType.Star) });
        upper.Children.Add(new LayoutAnchorablePane(sequences) { DockMinWidth = 146, DockWidth = new(14, GridUnitType.Star) });
        upper.Children.Add(new LayoutAnchorablePane(stepTree) { DockWidth = new(47, GridUnitType.Star) });
        upper.Children.Add(new LayoutAnchorablePane(variables) { DockMinWidth = 180, DockWidth = new(19, GridUnitType.Star) });
        var root = new LayoutPanel { Orientation = Orientation.Vertical };
        root.Children.Add(upper);
        root.Children.Add(new LayoutAnchorablePane(properties) { DockMinHeight = 175, DockHeight = new(30, GridUnitType.Star) });
        DockHost.Layout = new LayoutRoot { RootPanel = root };
    }

    static void Reveal(LayoutAnchorable pane)
    {
        if (pane.IsHidden) pane.Show();
        if (pane.IsAutoHidden) pane.ToggleAutoHide();
        pane.IsActive = true;
    }

    void AddViewMenu(LayoutAnchorable pane)
    {
        var menu = new MenuItem { Header = pane.ContentId };
        MenuItem Command(string label, Action action)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
            return item;
        }
        Command("显示", () => Reveal(pane));
        var locked = Command("锁定位置", () => SetLocked(pane, pane.CanMove));
        var dock = Command("停靠", () => { Reveal(pane); if (pane.IsFloating) pane.Dock(); });
        var floating = Command("悬浮", () => { Reveal(pane); pane.Float(); });
        var hide = Command("自动隐藏", () =>
        {
            if (pane.IsHidden) pane.Show();
            pane.ToggleAutoHide();
        });
        var close = Command("关闭窗格", () => pane.Hide());
        menu.SubmenuOpened += (_, _) =>
        {
            locked.IsChecked = !pane.CanMove;
            hide.IsChecked = pane.IsAutoHidden;
            dock.IsEnabled = pane.CanMove;
            floating.IsEnabled = pane.CanFloat && !pane.IsFloating;
            hide.IsEnabled = pane.CanAutoHide && !pane.IsFloating;
            close.IsEnabled = pane.CanHide && !pane.IsHidden;
        };
        Views.Items.Add(menu);
    }

    static void SetLocked(LayoutAnchorable pane, bool locked)
    {
        if (locked)
        {
            Reveal(pane);
            if (pane.IsFloating) pane.Dock();
        }
        pane.CanAutoHide = pane.CanHide = pane.CanFloat = pane.CanMove = !locked;
    }

    void ShowProperties(int page)
    {
        if (Current == null) return;
        Reveal(properties);
        Current.Bottom.SelectedIndex = page;
    }

    void BindViews(SequenceEditor? editor)
    {
        ((ContentControl)types.Content).Content = editor?.Types;
        ((ContentControl)sequences.Content).Content = editor?.SequencePane;
        ((ContentControl)stepTree.Content).Content = editor?.StepPane;
        ((ContentControl)variables.Content).Content = editor?.VariablePane;
        ((ContentControl)properties.Content).Content = editor?.Bottom;
        Empty.Visibility = editor == null ? Visibility.Visible : Visibility.Collapsed;
        DockHost.Visibility = editor == null ? Visibility.Collapsed : Visibility.Visible;
        Views.IsEnabled = editor != null;
        SetFloatingVisible(editor != null);
    }

    void SetFloatingVisible(bool visible)
    {
        foreach (var window in DockHost.FloatingWindows.ToArray())
            if (visible) window.Show(); else window.Hide();
    }
}
