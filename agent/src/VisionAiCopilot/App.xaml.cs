using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace VisionAiCopilot;

public partial class App : Application
{
    public App()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            ReportCrash(args.ExceptionObject as Exception ?? new Exception(args.ExceptionObject?.ToString() ?? "未知错误"), showMessage: false);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            ReportCrash(args.Exception, showMessage: false);
            args.SetObserved();
        };
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs args)
    {
        ReportCrash(args.Exception, showMessage: true);
        args.Handled = true;
    }

    private static void ReportCrash(Exception exception, bool showMessage)
    {
        var text = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {exception}\r\n\r\n";
        foreach (var directory in CrashLogDirectories())
        {
            try
            {
                Directory.CreateDirectory(directory);
                File.AppendAllText(Path.Combine(directory, "crash.log"), text);
            }
            catch
            {
                // 崩溃日志写不进去时不能再抛新异常盖住原始错误。
            }
        }

        if (showMessage)
        {
            try
            {
                MessageBox.Show(
                    $"VisionAiCopilot 出错了，详情已写入程序目录的 crash.log。\r\n\r\n{exception.Message}",
                    "VisionAiCopilot",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            catch
            {
            }
        }
    }

    private static IEnumerable<string> CrashLogDirectories()
    {
        yield return AppContext.BaseDirectory;
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrWhiteSpace(appData))
        {
            yield return Path.Combine(appData, "VisionAiCopilot");
        }
    }
}
