using QQDataOptimizer.Services;

namespace QQDataOptimizer.Common;

/// <summary>任务页 VM 基类：日志/进度事件、取消令牌、忙状态；同一时刻只允许一个长任务运行。</summary>
public abstract class TaskViewModelBase : ObservableObject
{
    private static int _activeTaskCount;
    private bool _isBusy;
    private CancellationTokenSource? _cts;

    /// <summary>全局任务活动变化（用于刷新 CanStartTask）。</summary>
    protected static event Action? TaskActivityChanged;

    /// <summary>日志行事件（页面订阅后转发给日志控件）。</summary>
    public event Action<string>? Log;

    /// <summary>进度事件（页面订阅后转发给进度控件）。</summary>
    public event Action<ProgressInfo>? ProgressReport;

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    /// <summary>当前没有任务运行时才可开始（含其他页面的任务），避免并发修改同一批 QQ 数据。</summary>
    public bool CanStartTask => !IsBusy && Volatile.Read(ref _activeTaskCount) == 0;

    public RelayCommand CancelCommand { get; }

    protected TaskViewModelBase()
    {
        CancelCommand = new RelayCommand(_ => _cts?.Cancel(), _ => _cts is not null);
        TaskActivityChanged += () => OnPropertyChanged(nameof(CanStartTask));
    }

    /// <summary>任务开始：占用全局执行权、创建取消令牌并置忙；若已有任务则返回 false。</summary>
    protected bool TryBeginRun(out CancellationToken ct)
    {
        if (Interlocked.CompareExchange(ref _activeTaskCount, 1, 0) != 0)
        {
            ct = CancellationToken.None;
            return false;
        }
        _cts = new CancellationTokenSource();
        IsBusy = true;
        CancelCommand.RaiseCanExecuteChanged();
        TaskActivityChanged?.Invoke();
        ct = _cts.Token;
        return true;
    }

    /// <summary>任务结束：释放令牌并清除忙状态。</summary>
    protected void EndRun()
    {
        if (_cts is null)
            return;
        _cts.Dispose();
        _cts = null;
        IsBusy = false;
        CancelCommand.RaiseCanExecuteChanged();
        Interlocked.Exchange(ref _activeTaskCount, 0);
        TaskActivityChanged?.Invoke();
    }

    /// <summary>确保任务未被取消，否则抛 OperationCanceledException。</summary>
    protected void ThrowIfCancelled(CancellationToken ct) => ct.ThrowIfCancellationRequested();

    /// <summary>显示到界面并同步写入持久化日志（Info）。</summary>
    protected void EmitLog(string line)
    {
        AppLog.Info("界面", line);
        Log?.Invoke(line);
    }

    /// <summary>显示错误并写入完整异常堆栈到持久化日志。</summary>
    protected void EmitError(string line, Exception? exception = null)
    {
        AppLog.Error("界面", line, exception);
        Log?.Invoke(line);
    }

    protected void EmitProgress(ProgressInfo p) => ProgressReport?.Invoke(p);

    /// <summary>把进度直接交给订阅者；控件自行切回 UI 线程，避免 Progress&lt;T&gt; 二次排队。</summary>
    protected IProgress<ProgressInfo> ProgressAdapter() => new DirectProgress(EmitProgress);

    private sealed class DirectProgress(Action<ProgressInfo> report) : IProgress<ProgressInfo>
    {
        public void Report(ProgressInfo value) => report(value);
    }
}
