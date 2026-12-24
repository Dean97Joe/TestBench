using System.Windows;
namespace TestPlatform;

public static class AppMode
{
    public static bool CanControlStation { get; internal set; }
}

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            AppMode.CanControlStation = args.Any(a =>
                string.Equals(a, "--debug", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(a, "--admin", StringComparison.OrdinalIgnoreCase));
            var app = new Application();
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/TestPlatform.Desktop;component/Themes/AppTheme.xaml", UriKind.Relative)
            });
            var window = new MainWindow();
            if (args.Contains("--smoke"))
            {
                window.Measure(new Size(1280, 800));
                window.Arrange(new Rect(0, 0, 1280, 800));
                window.Close();
                return 0;
            }
            return app.Run(window);
        }
        catch (Exception ex)
        {
            if (!args.Contains("--smoke")) MessageBox.Show(ex.GetBaseException().Message, "启动失败");
            else Console.Error.WriteLine(ex);
            return 2;
        }
    }
}
