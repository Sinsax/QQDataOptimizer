using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using QQDataOptimizer.Services;

namespace QQDataOptimizer.Views;

public sealed partial class WorkbenchPage : Page
{
    public WorkbenchViewModel VM { get; } = new();
    private Style? _primaryButtonStyle;

    public WorkbenchPage()
    {
        InitializeComponent();
        VM.Log += line => ProgressControl.Log(line);
        VM.ProgressReport += p => ProgressControl.SetProgress(p);
        VM.PropertyChanged += VM_PropertyChanged;
        VM.ConfirmationRequested += ShowReoptimizationConfirmationAsync;
        ProgressControl.StopRequested += (_, _) => VM.RequestStop();
        ProgressControl.SetStoppable(VM.IsBusy);
        UpdateButtonEmphasis();
    }

    /// <summary>右侧状态栏“重新扫描”：回到第 0 步并开始扫描，完成后自动解锁下面步骤。</summary>
    public void RequestScan()
    {
        RootScroll.ChangeView(null, 0, null, false);
        VM.RequestScan();
    }

    private void VM_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(VM.IsScanButtonHighlighted) or nameof(VM.IsExecuteButtonHighlighted))
            UpdateButtonEmphasis();
        if (e.PropertyName == nameof(VM.IsBusy))
            ProgressControl.SetStoppable(VM.IsBusy);
    }

    /// <summary>三种处理完成时高亮「重新扫描」并把「开始执行」降为次要按钮；反之相反。</summary>
    private void UpdateButtonEmphasis()
    {
        try
        {
            _primaryButtonStyle ??= Application.Current.Resources["PrimaryButtonStyle"] as Style;
            ScanButton.Style = VM.IsScanButtonHighlighted ? _primaryButtonStyle : null;
            ExecuteButton.Style = VM.IsExecuteButtonHighlighted ? _primaryButtonStyle : null;
        }
        catch (Exception ex)
        {
            AppLog.Warn("界面", "更新主按钮强调样式失败，保留默认按钮样式", ex);
        }
    }

    /// <summary>已有优化历史时，在任何重复处理发生前弹出确认；默认焦点在「取消」。</summary>
    private async Task<bool> ShowReoptimizationConfirmationAsync(string title, string message)
    {
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = title,
                Content = new TextBlock
                {
                    Text = message,
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 480,
                    LineHeight = 21,
                },
                PrimaryButtonText = "仍要继续",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
            };
            var result = await dialog.ShowAsync();
            return result == ContentDialogResult.Primary;
        }
        catch (Exception ex)
        {
            AppLog.Error("界面", "二次确认弹窗显示失败，已取消本次执行", ex);
            return false;
        }
    }
}
