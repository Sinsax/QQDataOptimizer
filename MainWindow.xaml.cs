using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using QQDataOptimizer.Common;
using QQDataOptimizer.Services;
using QQDataOptimizer.Views;

namespace QQDataOptimizer;

public partial class MainWindow : Window
{
    private const int MaxLogLines = 200;

    public WorkbenchViewModel VM { get; } = new();

    private readonly ObservableCollection<OpsItem> _ops = new();
    private readonly Queue<string> _recentLines = new();
    private ProgressInfo? _pendingProgress;
    private int _progressDispatchScheduled;
    private int _refreshToken;
    private double _progressPercent;
    private bool _progressIndeterminate;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = VM;
        SidebarOpsList.ItemsSource = _ops;
        StateChanged += Window_StateChanged;
        ProgressTrack.SizeChanged += ProgressTrack_SizeChanged;

        // 小屏幕/高缩放下按工作区等比缩小，避免窗口底部超出屏幕。
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, Math.Max(MinWidth, area.Width * 0.94));
        Height = Math.Min(Height, Math.Max(MinHeight, area.Height * 0.94));

        VM.Log += AppendLog;
        VM.ProgressReport += OnProgressReport;
        VM.PropertyChanged += VM_PropertyChanged;
        VM.ConfirmationRequested += ShowReoptimizationConfirmationAsync;
        AppState.StateChanged += RefreshSidebar;

        Loaded += (_, _) =>
        {
            AppLog.Info("窗口", "主窗口已创建");
            AppState.WindowHandle = new WindowInteropHelper(this).Handle;
            UpdateButtonEmphasis();
            VM.Init();
            RefreshSidebar();
            AppLog.Info("窗口", "单页工作台已加载");
        };
        Closing += (_, _) => AppLog.Info("窗口", "主窗口关闭，应用退出");
    }

    // ======================= 一体化标题栏 =======================

    private void MinButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaxButton_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        var maximized = WindowState == WindowState.Maximized;
        MaxButtonGlyph.Text = maximized ? "\uE923" : "\uE922";
        MaxButton.ToolTip = maximized ? "还原" : "最大化";
        RootLayout.Margin = maximized ? new Thickness(7) : new Thickness(0);
    }

    private void VM_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(VM.IsScanButtonHighlighted) or nameof(VM.IsExecuteButtonHighlighted))
            UpdateButtonEmphasis();
        if (e.PropertyName == nameof(VM.IsBusy))
        {
            StopButton.IsEnabled = VM.IsBusy;
            if (VM.IsBusy)
                LogExpander.IsExpanded = true;
        }
    }

    /// <summary>三种处理完成时高亮「重新扫描」并弱化「开始执行」；反之相反。</summary>
    private void UpdateButtonEmphasis()
    {
        try
        {
            var scanKey = VM.IsScanButtonHighlighted ? "PrimaryButton" : "SecondaryButton";
            var execKey = VM.IsExecuteButtonHighlighted ? "PrimaryButton" : "SecondaryButton";
            ScanButton.Style = (Style)FindResource(scanKey);
            ExecuteButton.Style = (Style)FindResource(execKey);
        }
        catch (Exception ex)
        {
            AppLog.Warn("界面", "更新主按钮强调样式失败，保留默认按钮样式", ex);
        }
    }

    private void StopButton_Click(object sender, RoutedEventArgs e)
    {
        StopButton.IsEnabled = false;
        VM.RequestStop();
    }

    private void SidebarRescanButton_Click(object sender, RoutedEventArgs e)
    {
        MainScroll.ScrollToTop();
        VM.RequestScan();
    }

    private void SidebarOpenLogsButton_Click(object sender, RoutedEventArgs e)
    {
        VM.OpenLogsCommand.Execute(null);
    }

    /// <summary>已有优化历史时弹出二次确认；默认结果按钮为取消。</summary>
    private Task<bool> ShowReoptimizationConfirmationAsync(string title, string message)
    {
        try
        {
            var result = MessageBox.Show(
                this,
                message + Environment.NewLine + Environment.NewLine + "点击「确定」仍要继续；点击「取消」取消本次执行。",
                title,
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning,
                MessageBoxResult.Cancel);
            return Task.FromResult(result == MessageBoxResult.OK);
        }
        catch (Exception ex)
        {
            AppLog.Error("界面", "二次确认弹窗显示失败，已取消本次执行", ex);
            return Task.FromResult(false);
        }
    }

    // ======================= 运行日志与进度 =======================

    private void AppendLog(string line)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => AppendLog(line)));
            return;
        }

        var stamped = $"[{DateTime.Now:HH:mm:ss}] {line}";
        _recentLines.Enqueue(stamped);
        while (_recentLines.Count > MaxLogLines)
            _recentLines.Dequeue();
        LogBox.Text = string.Join(Environment.NewLine, _recentLines);
        LogBox.ScrollToEnd();
        if (VM.IsBusy)
            LogExpander.IsExpanded = true;
    }

    private void OnProgressReport(ProgressInfo p)
    {
        if (Dispatcher.CheckAccess())
        {
            ApplyProgress(p);
            return;
        }

        Volatile.Write(ref _pendingProgress, p);
        if (Interlocked.Exchange(ref _progressDispatchScheduled, 1) != 0)
            return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(DrainProgress));
    }

    private void DrainProgress()
    {
        while (true)
        {
            var p = Interlocked.Exchange(ref _pendingProgress, null);
            if (p is null)
                break;
            ApplyProgress(p);
        }

        Interlocked.Exchange(ref _progressDispatchScheduled, 0);
        if (Volatile.Read(ref _pendingProgress) is not null
            && Interlocked.Exchange(ref _progressDispatchScheduled, 1) == 0)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(DrainProgress));
        }
    }

    private void ApplyProgress(ProgressInfo p)
    {
        var stage = FriendlyStage(p.Stage);
        var extra = p.Extra;
        switch (p.State)
        {
            case ProgressState.Completed:
                SetProgressVisual(false, 100);
                StatusText.Text = "✓ " + Join(stage, extra);
                break;

            case ProgressState.Cancelled:
                SetProgressVisual(false, 0);
                StatusText.Text = "已取消" + (string.IsNullOrWhiteSpace(extra) ? "" : " · " + extra);
                break;

            case ProgressState.Failed:
                SetProgressVisual(false, 0);
                StatusText.Text = "✗ " + Join(stage, extra);
                LogExpander.IsExpanded = true;
                break;

            default:
                if (p.Total <= 0)
                {
                    SetProgressVisual(true, 0);
                    StatusText.Text = string.IsNullOrWhiteSpace(extra) ? stage + "…" : stage + " · " + extra;
                }
                else
                {
                    var percent = Math.Min(Math.Max(p.Done * 100.0 / p.Total, 0), 100);
                    SetProgressVisual(false, Math.Min(percent, 99));
                    var progress = $"{Math.Min(p.Done, p.Total)}/{p.Total}";
                    StatusText.Text = Join(stage + " " + progress, extra);
                }
                break;
        }
    }

    // ======================= 自绘圆角进度条 =======================

    private void SetProgressVisual(bool indeterminate, double percent)
    {
        _progressIndeterminate = indeterminate;
        _progressPercent = percent;
        if (indeterminate)
        {
            ProgressFill.Width = 0;
            ProgressMarquee.Visibility = Visibility.Visible;
            StartMarqueeAnimation();
        }
        else
        {
            ProgressMarquee.Visibility = Visibility.Collapsed;
            MarqueeTransform.BeginAnimation(TranslateTransform.XProperty, null);
            if (ProgressTrack.ActualWidth > 0)
                ProgressFill.Width = ProgressTrack.ActualWidth * Math.Min(percent, 100) / 100.0;
        }
    }

    private void ProgressTrack_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_progressIndeterminate)
            StartMarqueeAnimation();
        else if (ProgressTrack.ActualWidth > 0)
            ProgressFill.Width = ProgressTrack.ActualWidth * Math.Min(_progressPercent, 100) / 100.0;
    }

    private void StartMarqueeAnimation()
    {
        var width = ProgressTrack.ActualWidth;
        if (width <= 0)
            return;
        var animation = new DoubleAnimation(-ProgressMarquee.Width, width, TimeSpan.FromSeconds(1.6))
        {
            RepeatBehavior = RepeatBehavior.Forever,
        };
        MarqueeTransform.BeginAnimation(TranslateTransform.XProperty, animation);
    }

    private static string Join(string head, string? tail)
        => string.IsNullOrWhiteSpace(tail) ? head : head + " · " + tail;

    private static string FriendlyStage(string stage) => stage switch
    {
        "" => "处理中",
        "扫描" => "正在扫描",
        "clean" => "清理缩略图",
        "recycle" => "移到回收站",
        "delete" => "永久删除",
        "promote" => "补回缺失原图",
        "dedup" => "扫描重复内容",
        "hash" => "计算文件哈希",
        "link" => "合并重复文件",
        _ => stage,
    };

    // ======================= 右侧状态栏 =======================

    private void RefreshSidebar()
    {
        var token = Interlocked.Increment(ref _refreshToken);
        Task.Run(() =>
        {
            var s = AppState.Settings;
            var dbPath = s.ResolveDbPath();
            string picStatus = "未扫描", emojiStatus = "未扫描", videoStatus = "未扫描";
            string scanHeadline = "尚未扫描";
            string scanDetail = "点击下方「重新扫描」开始";
            string driveText = "—";
            var ops = new List<OpsItem>();

            try
            {
                using var db = new HashCacheDb(dbPath);
                var sources = db.LoadDataSources();
                if (sources.TryGetValue("pic", out var pic))
                    picStatus = $"{pic.Files:N0} 个文件";
                if (sources.TryGetValue("emoji", out var emoji))
                    emojiStatus = $"{emoji.Files:N0} 个文件";
                if (sources.TryGetValue("video", out var video))
                    videoStatus = $"{video.Files:N0} 个文件";

                DateTime? latestScan = null;
                if (sources.Count > 0)
                {
                    latestScan = sources.Values.Max(v => v.ScannedAt);
                    scanHeadline = latestScan.Value.ToString("MM-dd HH:mm");
                    scanDetail = $"最近扫描 · {latestScan.Value:yyyy-MM-dd}";
                }

                var rawOps = db.LoadOps(40);
                var lines = rawOps.Select(ToOpsLine).ToList();
                if (latestScan is not null)
                {
                    var hasScanRecord = rawOps.Any(e => IsScanAction(e.Action)
                        && e.Time >= latestScan.Value.AddSeconds(-2)
                        && e.Time <= latestScan.Value.AddSeconds(120));
                    if (!hasScanRecord)
                    {
                        lines.Add(new OpsItem(latestScan.Value.ToString("MM-dd HH:mm"),
                            "扫描数据 · 更新数据库索引",
                            OpsSummary.BuildScanDetail(sources), latestScan.Value));
                    }
                }

                foreach (var line in lines.OrderByDescending(l => l.SortTime).Take(10))
                    ops.Add(line);
            }
            catch (Exception ex)
            {
                AppLog.Warn("界面", "刷新右侧状态栏失败", ex);
                scanHeadline = "读取失败";
                scanDetail = "详见日志文件";
                picStatus = emojiStatus = videoStatus = "—";
            }

            try
            {
                var picRoot = s.ResolvePicRoot();
                if (!string.IsNullOrWhiteSpace(picRoot) && Directory.Exists(picRoot))
                {
                    var info = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(picRoot)) ?? "");
                    driveText = UiFormat.Bytes(info.AvailableFreeSpace);
                }
            }
            catch
            {
                driveText = "—";
            }

            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (token != _refreshToken)
                    return;
                SidebarScanTime.Text = scanHeadline;
                SidebarScanDetail.Text = scanDetail;
                SidebarPic.Text = picStatus;
                SidebarEmoji.Text = emojiStatus;
                SidebarVideo.Text = videoStatus;
                SidebarDrive.Text = driveText;
                _ops.Clear();
                foreach (var op in ops)
                    _ops.Add(op);
                SidebarNoOpsText.Visibility = _ops.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }));
        });
    }

    private static bool IsScanAction(string action) => action is "扫描" or "scan";
    private static bool IsCleanAction(string action) => action is "回收站" or "永久删除" or "clean" or "清理";
    private static bool IsPromoteAction(string action) => action is "promote" or "提升";
    private static bool IsDedupAction(string action) => action is "dedup" or "去重";

    private static OpsItem ToOpsLine(HashCacheDb.OpsEntry e)
    {
        string title;
        var detail = string.IsNullOrWhiteSpace(e.Detail) ? "（无结果明细）" : e.Detail;
        if (IsCleanAction(e.Action))
        {
            title = e.Action switch
            {
                "回收站" => "清理缩略图 · 移到回收站",
                "永久删除" => "清理缩略图 · 永久删除",
                _ => "清理缩略图",
            };
            detail = $"{MonthsLabel(e.Mode)} · {detail}";
        }
        else if (IsPromoteAction(e.Action))
        {
            var mode = string.IsNullOrWhiteSpace(e.Mode) ? "自动选最高画质" : e.Mode;
            title = $"补回缺失原图 · {mode}";
        }
        else if (IsDedupAction(e.Action))
        {
            title = $"合并重复文件 · {ScopeLabel(e.Mode)}";
        }
        else if (IsScanAction(e.Action))
        {
            title = "扫描数据 · 更新数据库索引";
        }
        else
        {
            title = string.IsNullOrWhiteSpace(e.Action) ? "操作" : e.Action;
            if (!string.IsNullOrWhiteSpace(e.Mode))
                title += " · " + e.Mode;
        }
        return new OpsItem(e.Time.ToString("MM-dd HH:mm"), title, detail, e.Time);
    }

    private static string MonthsLabel(string mode)
        => string.IsNullOrWhiteSpace(mode) ? "全部月份" : $"月份 {mode.Trim()}";

    private static string ScopeLabel(string scope)
    {
        if (string.IsNullOrWhiteSpace(scope))
            return "范围未记录";
        if (scope.Equals("all", StringComparison.OrdinalIgnoreCase))
            return "全部类型（图片/表情/视频）";
        var labels = new List<string>();
        foreach (var token in TextUtil.SplitTrimmed(scope, ','))
        {
            labels.Add(token.ToLowerInvariant() switch
            {
                "ori" => "图片",
                "emoji" => "表情",
                "video" => "视频",
                "all" => "全部类型",
                _ => token,
            });
        }
        return labels.Count == 0 ? "范围未记录" : string.Join(" + ", labels);
    }

    private sealed class OpsItem
    {
        public string Time { get; }
        public string Title { get; }
        public string Detail { get; }
        public DateTime SortTime { get; }

        public OpsItem(string time, string title, string detail, DateTime sortTime)
        {
            Time = time;
            Title = title;
            Detail = detail;
            SortTime = sortTime;
        }
    }
}
