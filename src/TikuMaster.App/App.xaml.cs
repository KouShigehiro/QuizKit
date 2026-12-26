using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace TikuMaster.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KouShigehiro", "QuizKit", "logs");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "error.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {e.Exception}\n\n");
        }
        catch
        {
            // 日志写入失败不影响错误提示
        }

        MessageBox.Show("程序遇到了一点小问题，已记录错误日志。\n\n" + e.Exception.Message + "\n\n你可以关闭提示后继续操作，或重新启动知答。",
            "知答 QuizKit · 提示", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}
