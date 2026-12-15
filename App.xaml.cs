using System.Windows;
using System.Windows.Threading;
using QQDataOptimizer.Services;

namespace QQDataOptimizer;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        AppLog.Initialize();
        AppLog.Info("应用", $"启动：.NET={Environment.Version}，系统={Environment.OSVersion}，64位={Environment.Is64BitProcess}，CPU={Environment.ProcessorCount}");

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            var ex = args.ExceptionObject as Exception;
            AppLog.Error("应用", $"后台未处理异常（IsTerminating={args.IsTerminating}）", ex);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            AppLog.Error("应用", "未观察的任务异常", args.Exception);
            args.SetObserved();
        };

        try
        {
            AppLog.Info("应用", "正在创建主窗口");
            var window = new MainWindow();
            MainWindow = window;
            window.Show();
            AppLog.Info("应用", "主窗口已显示");
        }
        catch (Exception ex)
        {
            AppLog.Error("应用", "启动主窗口失败", ex);
            throw;
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLog.Error("应用", "UI 线程未处理异常", e.Exception);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        AppLog.Info("应用", "应用退出");
        AppLog.Shutdown();
        base.OnExit(e);
    }
}
