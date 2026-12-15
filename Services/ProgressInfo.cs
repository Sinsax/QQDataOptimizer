namespace QQDataOptimizer.Services;

/// <summary>进度的生命周期状态。只有 ViewModel 在整个任务真正结束时才发送 Completed/Failed/Cancelled。</summary>
public enum ProgressState
{
    Running = 0,
    Completed = 1,
    Cancelled = 2,
    Failed = 3,
}

/// <summary>进度报告：阶段、已完成数、总数、附加文本；State 默认 Running，兼容已有服务层报告。</summary>
public record ProgressInfo(string Stage, int Done, int Total, string? Extra = null, ProgressState State = ProgressState.Running);
