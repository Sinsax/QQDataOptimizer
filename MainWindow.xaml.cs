using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using QQDataOptimizer.Common;
using QQDataOptimizer.Services;
using QQDataOptimizer.Views;

namespace QQDataOptimizer;

public sealed partial class MainWindow : Window
{
    private WorkbenchPage? _workbench;

    public MainWindow()
    {
        InitializeComponent();
        Title = "QQ 数据优化";
        AppLog.Info("窗口", "主窗口已创建");
        Closed += (_, _) =>
        {
            AppLog.Info("窗口", "主窗口关闭，应用退出");
            AppLog.Shutdown();
        };
        AppState.WindowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        ResizeAndCenterDips(1080, 700);
        AppState.StateChanged += () => RightPanel.Refresh();

        // 单页工作台：扫描、对象、操作、确认与诊断全部在一页。
        if (ContentFrame.Navigate(typeof(WorkbenchPage)))
        {
            _workbench = ContentFrame.Content as WorkbenchPage;
            AppLog.Info("窗口", "单页工作台已加载");
        }
        else
        {
            AppLog.Error("窗口", "单页工作台加载失败");
        }
    }

    /// <summary>按 DIP 设置窗口尺寸并居中到当前显示器工作区（AppWindow 使用物理像素，需按 DPI 换算）。</summary>
    private void ResizeAndCenterDips(int width, int height)
    {
        var dpi = GetDpiForWindow(AppState.WindowHandle);
        var scale = dpi / 96.0;
        var physicalWidth = (int)Math.Round(width * scale);
        var physicalHeight = (int)Math.Round(height * scale);

        try
        {
            var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
            var work = display.WorkArea;
            // 小屏幕/高缩放下按工作区等比缩小，避免窗口底部超出屏幕；页面本身可滚动。
            var fit = Math.Min(1.0, Math.Min(work.Width / (double)physicalWidth, work.Height / (double)physicalHeight));
            if (fit < 1.0)
            {
                physicalWidth = Math.Max(640, (int)Math.Floor(physicalWidth * fit));
                physicalHeight = Math.Max(480, (int)Math.Floor(physicalHeight * fit));
            }
            AppWindow.Resize(new Windows.Graphics.SizeInt32(physicalWidth, physicalHeight));
            var x = work.X + Math.Max(0, (work.Width - physicalWidth) / 2);
            var y = work.Y + Math.Max(0, (work.Height - physicalHeight) / 2);
            AppWindow.Move(new Windows.Graphics.PointInt32(x, y));
        }
        catch (Exception ex)
        {
            AppWindow.Resize(new Windows.Graphics.SizeInt32(physicalWidth, physicalHeight));
            AppLog.Warn("窗口", "窗口居中失败，保留系统默认位置", ex);
        }
    }

    /// <summary>窗口变窄时自动收起右侧状态栏，把空间留给主工作区。</summary>
    private void ContentHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var compact = e.NewSize.Width < 980;
        RightColumn.Width = new GridLength(compact ? 0 : 290);
        RightPane.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    /// <summary>右侧栏快捷扫描：滚回第 0 步并触发扫描；正在执行任务时只提示、不并发启动。</summary>
    private void RightPanel_RefreshRequested(object sender, System.EventArgs e)
    {
        _workbench ??= ContentFrame.Content as WorkbenchPage;
        _workbench?.RequestScan();
    }
}
