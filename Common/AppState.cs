using QQDataOptimizer.Services;

namespace QQDataOptimizer.Common;

/// <summary>应用级共享状态：配置（全局单例）与主窗口句柄（FolderPicker 等需要）。</summary>
public static class AppState
{
    public static Settings Settings { get; set; } = Settings.Load();

    public static nint WindowHandle { get; set; }

    /// <summary>数据源/DB/扫描状态变化时触发（单页工作台扫描或优化完成时刷新右侧状态）。</summary>
    public static event Action? StateChanged;

    public static void NotifyStateChanged() => StateChanged?.Invoke();
}
