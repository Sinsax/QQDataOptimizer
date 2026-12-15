using Microsoft.UI.Xaml;
using QQDataOptimizer.Services;

namespace QQDataOptimizer;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
        AppLog.Initialize();
        AppLog.Info("应用", $"启动：.NET={Environment.Version}，系统={Environment.OSVersion}，64位={Environment.Is64BitProcess}，CPU={Environment.ProcessorCount}");

        UnhandledException += (_, e) =>
            AppLog.Error("应用", "UI 线程未处理异常", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            var ex = e.ExceptionObject as Exception;
            AppLog.Error("应用", $"后台未处理异常（IsTerminating={e.IsTerminating}）", ex);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppLog.Error("应用", "未观察的任务异常", e.Exception);
            e.SetObserved();
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            AppLog.Info("应用", "正在创建主窗口");
            _window = new MainWindow();
            _window.Activate();
            AppLog.Info("应用", "主窗口已显示");
        }
        catch (Exception ex)
        {
            AppLog.Error("应用", "启动主窗口失败", ex);
            throw;
        }
    }
}
