using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using QQDataOptimizer.Services;

namespace QQDataOptimizer.Controls;

/// <summary>
/// 通用任务进度 + 日志控件：任何线程调用均安全。
/// 后台线程的高频进度只保留“最新一条”，合并到已有的一次 Dispatcher 回调中，避免大量文件时灌满 UI 队列。
/// </summary>
public sealed partial class TaskProgressControl : UserControl
{
    private const int MaxLogLines = 200;
    private readonly DispatcherQueue _dispatcher;
    private readonly Queue<string> _recentLines = new();
    private ProgressInfo? _pendingProgress;
    private int _progressDispatchScheduled;

    /// <summary>用户点击“停止”按钮（扫描/优化进行中才显示）。</summary>
    public event EventHandler? StopRequested;

    public TaskProgressControl()
    {
        InitializeComponent();
        _dispatcher = DispatcherQueue.GetForCurrentThread();
    }

    /// <summary>追加一行日志（时间戳前缀）。只保留最近 200 行，避免长任务把 UI 文本框越撑越大。</summary>
    public void Log(string line)
    {
        var stamped = $"[{DateTime.Now:HH:mm:ss}] {line}";
        RunOnUi(() =>
        {
            _recentLines.Enqueue(stamped);
            while (_recentLines.Count > MaxLogLines)
                _recentLines.Dequeue();
            LogBox.Text = string.Join("\r\n", _recentLines);
            LogBox.SelectionStart = LogBox.Text.Length;
            LogBox.SelectionLength = 0;
        });
    }

    /// <summary>显示/隐藏并启用/禁用“停止”按钮；任务开始时自动展开日志区。</summary>
    public void SetStoppable(bool value)
        => RunOnUi(() =>
        {
            StopButton.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            StopButton.IsEnabled = value;
            if (value)
                DetailsExpander.IsExpanded = true;
        });

    private void StopButton_Click(object sender, RoutedEventArgs e)
    {
        StopButton.IsEnabled = false;
        StopRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 更新进度（可从任意线程调用）。后台线程只写最新一条并合并一次 Dispatcher 回调，
    /// 即使批量文件产生上千次进度，也不会让 UI 线程排队卡死。
    /// Running 状态即使阶段计数到顶也只显示 99%，只有 Completed 才显示 100%。
    /// </summary>
    public void SetProgress(ProgressInfo p)
    {
        if (_dispatcher.HasThreadAccess)
        {
            ApplyProgress(p);
            return;
        }

        Volatile.Write(ref _pendingProgress, p);
        if (Interlocked.Exchange(ref _progressDispatchScheduled, 1) != 0)
            return;
        if (!_dispatcher.TryEnqueue(DrainProgress))
            Interlocked.Exchange(ref _progressDispatchScheduled, 0);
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
        // 排空后到复位之间又有新进度：再排一次，保证最后一条不会丢。
        if (Volatile.Read(ref _pendingProgress) is not null
            && Interlocked.Exchange(ref _progressDispatchScheduled, 1) == 0
            && !_dispatcher.TryEnqueue(DrainProgress))
        {
            Interlocked.Exchange(ref _progressDispatchScheduled, 0);
        }
    }

    private void ApplyProgress(ProgressInfo p)
    {
        var stage = FriendlyStage(p.Stage);
        var extra = p.Extra;

        switch (p.State)
        {
            case ProgressState.Completed:
                Progress.IsIndeterminate = false;
                Progress.Value = 100;
                StatusText.Text = "✓ " + Join(stage, extra);
                break;

            case ProgressState.Cancelled:
                Progress.IsIndeterminate = false;
                Progress.Value = 0;
                StatusText.Text = "已取消" + (string.IsNullOrWhiteSpace(extra) ? "" : " · " + extra);
                break;

            case ProgressState.Failed:
                Progress.IsIndeterminate = false;
                Progress.Value = 0;
                StatusText.Text = "✗ " + Join(stage, extra);
                DetailsExpander.IsExpanded = true;
                break;

            default:
                if (p.Total <= 0)
                {
                    Progress.IsIndeterminate = true;
                    StatusText.Text = string.IsNullOrWhiteSpace(extra) ? stage + "…" : stage + " · " + extra;
                }
                else
                {
                    var percent = Math.Clamp(p.Done * 100.0 / p.Total, 0, 100);
                    Progress.IsIndeterminate = false;
                    Progress.Value = Math.Min(percent, 99);
                    var progress = $"{Math.Min(p.Done, p.Total)}/{p.Total}";
                    StatusText.Text = Join(stage + " " + progress, extra);
                }
                break;
        }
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

    private void RunOnUi(Action action)
    {
        if (_dispatcher.HasThreadAccess)
        {
            action();
            return;
        }
        _dispatcher.TryEnqueue(() => action());
    }

    /// <summary>清空日志与进度。</summary>
    public void Clear()
        => RunOnUi(() =>
        {
            Interlocked.Exchange(ref _pendingProgress, null);
            _recentLines.Clear();
            LogBox.Text = "";
            StatusText.Text = "准备就绪";
            Progress.IsIndeterminate = false;
            Progress.Value = 0;
        });
}
