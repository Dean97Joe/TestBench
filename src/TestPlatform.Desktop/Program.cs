using System.Windows;
namespace TestPlatform;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            var app=new Application();
            var window=new MainWindow();
            if(args.Contains("--smoke"))
            {
                window.Measure(new Size(1280,800));
                window.Arrange(new Rect(0,0,1280,800));
                window.Close();
                return 0;
            }
            return app.Run(window);
        }
        catch(Exception ex)
        {
            if(!args.Contains("--smoke"))MessageBox.Show(ex.GetBaseException().Message,"启动失败");
            else Console.Error.WriteLine(ex);
            return 2;
        }
    }
}

