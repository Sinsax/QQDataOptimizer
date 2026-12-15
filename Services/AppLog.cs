using System.Globalization;
using System.Text;

namespace QQDataOptimizer.Services;

/// <summary>日志级别。默认记录 Info 及以上；排查细节时可把 MinimumLevel 调为 Debug。</summary>
public enum AppLogLevel
{
    Debug = 0,
    Info = 1,
    Warn = 2,
    Error = 3,
}

/// <summary>
/// 轻量持久化日志：按天写入 %LOCALAPPDATA%\QQDataOptimizer\logs\qqdo-yyyyMMdd.log。
/// 纯 .NET、线程安全；每行追加后立即关闭文件，运行中可被记事本/Get-Content 等工具直接打开。
/// 写日志失败绝不影响扫描/清理/去重主流程。
/// </summary>
public static class AppLog
{
    private const int RetentionDays = 14;
    private static readonly object Gate = new();
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private static string _directory = DefaultDirectory();
    private static bool _initialized;

    /// <summary>最低输出级别。可在排障时设为 Debug。</summary>
    public static AppLogLevel MinimumLevel { get; set; } = AppLogLevel.Info;

    /// <summary>日志目录（首次访问时会创建）。</summary>
    public static string LogDirectory
    {
        get
        {
            EnsureInitialized();
            return _directory;
        }
    }

    /// <summary>当天日志文件完整路径；文件不可写时也返回稳定路径，不抛异常。</summary>
    public static string CurrentLogFile
    {
        get
        {
            var today = DateOnly.FromDateTime(DateTime.Now);
            lock (Gate)
            {
                try
                {
                    EnsureInitializedLocked();
                    Directory.CreateDirectory(_directory);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[AppLog] 准备日志目录失败：{ex.Message}");
                }
                return Path.Combine(_directory, FileName(today));
            }
        }
    }

    private static string DefaultDirectory()
        => Path.Combine(Settings.DefaultConfigDir, "logs");

    private static string FileName(DateOnly date) => $"qqdo-{date:yyyyMMdd}.log";

    /// <summary>指定日志目录；传 null 恢复默认目录。目录不存在会自动创建。</summary>
    public static void Initialize(string? directory = null)
    {
        var target = string.IsNullOrWhiteSpace(directory) ? DefaultDirectory() : Path.GetFullPath(directory);
        lock (Gate)
        {
            if (_initialized && string.Equals(_directory, target, StringComparison.OrdinalIgnoreCase))
                return;
            _directory = target;
            _initialized = false;
            EnsureInitializedLocked();
        }
    }

    public static void Debug(string category, string message) => WriteCore(AppLogLevel.Debug, category, message, null);
    public static void Info(string category, string message) => WriteCore(AppLogLevel.Info, category, message, null);
    public static void Warn(string category, string message, Exception? exception = null) => WriteCore(AppLogLevel.Warn, category, message, exception);
    public static void Error(string category, string message, Exception? exception = null) => WriteCore(AppLogLevel.Error, category, message, exception);

    /// <summary>保留的退出钩子：日志按行写入并立即关闭文件，无需额外刷新。</summary>
    public static void Shutdown()
    {
        // 无持久文件句柄；此处保留方法用于明确标记应用退出点。
    }

    private static void WriteCore(AppLogLevel level, string category, string message, Exception? exception)
    {
        if (level < MinimumLevel)
            return;

        var now = DateTime.Now;
        var line = FormatLine(now, level, category, message, exception);
        lock (Gate)
        {
            try
            {
                EnsureInitializedLocked();
                Directory.CreateDirectory(_directory);
                var path = Path.Combine(_directory, FileName(DateOnly.FromDateTime(now)));
                var bytes = Utf8NoBom.GetBytes(line + Environment.NewLine);
                // 每次追加后就关闭：运行期间普通文本编辑器也能直接打开日志（不会遇到共享冲突）。
                using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite,
                    4096, FileOptions.SequentialScan);
                stream.Write(bytes, 0, bytes.Length);
            }
            catch (Exception ex)
            {
                // 日志系统本身必须“永不影响主流程”；改写到调试输出便于本地附加调试器时发现。
                System.Diagnostics.Debug.WriteLine($"[AppLog] 写入失败：{ex}");
            }
        }
    }

    private static string FormatLine(DateTime now, AppLogLevel level, string category, string message, Exception? exception)
    {
        var sb = new StringBuilder(message.Length + (exception?.ToString().Length ?? 0) + 96);
        sb.Append(now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture));
        sb.Append(' ').Append(now.ToString("zzz", CultureInfo.InvariantCulture));
        sb.Append(" [").Append(level.ToString().ToUpperInvariant()).Append("] [").Append(category).Append("] ");
        sb.Append(message.Replace("\r\n", "\n").Replace("\n", Environment.NewLine + "    "));
        if (exception is not null)
        {
            sb.AppendLine();
            sb.Append("    ").Append(exception.ToString().Replace("\r\n", "\n").Replace("\n", Environment.NewLine + "    "));
        }
        return sb.ToString();
    }

    private static void EnsureInitialized()
    {
        if (_initialized)
            return;
        lock (Gate)
        {
            if (!_initialized)
                EnsureInitializedLocked();
        }
    }

    private static void EnsureInitializedLocked()
    {
        if (_initialized)
            return;

        _initialized = true;
        try
        {
            Directory.CreateDirectory(_directory);
            CleanupOldLogsLocked();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AppLog] 初始化日志目录失败：{ex.Message}");
        }
    }

    private static void CleanupOldLogsLocked()
    {
        try
        {
            if (!Directory.Exists(_directory))
                return;
            var cutoff = DateTime.Now.AddDays(-RetentionDays);
            foreach (var file in Directory.EnumerateFiles(_directory, "qqdo-*.log"))
            {
                try
                {
                    if (File.GetLastWriteTime(file) < cutoff)
                        File.Delete(file);
                }
                catch
                {
                    // 某个旧文件被查看器占用时忽略，下次启动再清理
                }
            }
        }
        catch
        {
            // 清理过期日志失败不影响当前日志写入
        }
    }
}
