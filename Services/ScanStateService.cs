using System.Diagnostics;
using System.IO.Enumeration;

namespace QQDataOptimizer.Services;

/// <summary>扫描快照：全量枚举+分类（不含哈希），结果落 data_sources 统计行。</summary>
public static class ScanStateService
{
    /// <summary>扫描全部（或指定）月份，更新 data_sources，返回内存快照。</summary>
    public static async Task<List<MonthScanResult>> ScanAllAsync(
        string picRoot, IEnumerable<string>? only,
        string dbPath,
        IProgress<ProgressInfo>? progress, CancellationToken ct,
        bool updateDataSource = true)
    {
        var totalWatch = Stopwatch.StartNew();
        var months = await Task.Run(() => PicScanner.ListMonths(picRoot, only), ct).ConfigureAwait(false);
        AppLog.Info("扫描", $"图片快照开始：根目录={picRoot}，月份={months.Count}，写入数据源={updateDataSource}");
        var results = new List<MonthScanResult>();
        long files = 0, size = 0;
        var done = 0;
        try
        {
            foreach (var month in months)
            {
                ct.ThrowIfCancellationRequested();
                var monthWatch = Stopwatch.StartNew();
                var r = await Task.Run(() => PicScanner.ScanMonth(picRoot, month), ct).ConfigureAwait(false);
                results.Add(r);
                // 精确统计：Ori 文件数（非基名数）+ Ori 字节 + Thumb 字节
                var (oriFiles, oriBytes) = await Task.Run(() => CountOriFiles(Path.Combine(picRoot, month, "Ori")), ct).ConfigureAwait(false);
                files += oriFiles + r.Safe.Count + r.Keep.Count;
                size += oriBytes + r.SafeBytes + r.KeepBytes;
                done++;
                monthWatch.Stop();
                AppLog.Info("扫描", $"月份完成：{month}，耗时={monthWatch.ElapsedMilliseconds}ms，Ori文件={oriFiles:N0}，Thumb={r.Safe.Count + r.Keep.Count:N0}，Safe={r.Safe.Count}，Keep={r.Keep.Count}");
                if (monthWatch.ElapsedMilliseconds >= 1000)
                    AppLog.Warn("扫描", $"慢月份：{month} 用时 {monthWatch.Elapsed.TotalSeconds:F2}s");
                progress?.Report(new ProgressInfo("扫描", done, months.Count, month));
            }
            if (updateDataSource)
            {
                using var db = new HashCacheDb(dbPath);
                db.UpsertDataSource("pic", picRoot, files, size);
            }
            totalWatch.Stop();
            var seconds = Math.Max(totalWatch.Elapsed.TotalSeconds, 0.001);
            AppLog.Info("扫描", $"图片快照完成：月份={months.Count}，文件={files:N0}，大小={FormatBytes(size)}，耗时={totalWatch.Elapsed.TotalSeconds:F2}s，吞吐={files / seconds:N0} 文件/秒");
            return results;
        }
        catch (OperationCanceledException)
        {
            AppLog.Warn("扫描", $"图片快照已取消：已完成 {done}/{months.Count} 月，耗时 {totalWatch.Elapsed.TotalSeconds:F2}s");
            throw;
        }
        catch (Exception ex)
        {
            AppLog.Error("扫描", $"图片快照失败：已完成 {done}/{months.Count} 月，耗时 {totalWatch.Elapsed.TotalSeconds:F2}s", ex);
            throw;
        }
    }

    /// <summary>统计 Ori 目录文件数与字节数（FileSystemEnumerable 零额外 IO）。</summary>
    private static (long Files, long Bytes) CountOriFiles(string oriDir)
    {
        if (!Directory.Exists(oriDir))
            return (0, 0);
        long f = 0, s = 0;
        var enumerable = new FileSystemEnumerable<long>(oriDir,
            (ref FileSystemEntry entry) => entry.Length,
            new EnumerationOptions { RecurseSubdirectories = false })
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory,
        };
        foreach (var len in enumerable)
        {
            f++;
            s += len;
        }
        return (f, s);
    }

    /// <summary>统计指定目录全部文件（文件数+字节数），写入 data_sources 行。</summary>
    public static async Task ScanDataSourceStatsAsync(
        string dir, string scope, string dbPath,
        IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        var stage = scope switch { "video" => "统计视频", "emoji" => "统计表情", _ => "统计文件" };
        progress?.Report(new ProgressInfo(stage, 0, 0, "正在读取目录…"));
        AppLog.Info("扫描", $"开始统计数据源：scope={scope}，目录={dir}");

        long files = 0, size = 0;
        try
        {
            (files, size) = await Task.Run(() =>
            {
                long f = 0, s = 0;
                var reportWatch = Stopwatch.StartNew();
                long lastReport = 0;
                // FileSystemEnumerable 在目录枚举时直接带出 Length，无需逐文件打开句柄（十几万文件秒级）
                var enumerable = new FileSystemEnumerable<long>(dir,
                    (ref FileSystemEntry entry) => entry.Length,
                    new EnumerationOptions
                    {
                        RecurseSubdirectories = true,
                        IgnoreInaccessible = true,
                    })
                {
                    ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory,
                };
                foreach (var len in enumerable)
                {
                    ct.ThrowIfCancellationRequested();
                    f++;
                    s += len;
                    if (reportWatch.ElapsedMilliseconds - lastReport >= 150)
                    {
                        lastReport = reportWatch.ElapsedMilliseconds;
                        progress?.Report(new ProgressInfo(stage, 0, 0, $"已发现 {f:N0} 个文件"));
                    }
                }
                return (f, s);
            }, ct).ConfigureAwait(false);

            using var db = new HashCacheDb(dbPath);
            db.UpsertDataSource(scope, dir, files, size);
            watch.Stop();
            var seconds = Math.Max(watch.Elapsed.TotalSeconds, 0.001);
            AppLog.Info("扫描", $"数据源统计完成：scope={scope}，文件={files:N0}，大小={FormatBytes(size)}，耗时={watch.Elapsed.TotalSeconds:F2}s，吞吐={files / seconds:N0} 文件/秒");
            progress?.Report(new ProgressInfo(stage, 0, 0, $"{files:N0} 个文件，{FormatBytes(size)}"));
        }
        catch (OperationCanceledException)
        {
            AppLog.Warn("扫描", $"数据源统计已取消：scope={scope}");
            throw;
        }
        catch (Exception ex)
        {
            AppLog.Error("扫描", $"数据源统计失败：scope={scope}，目录={dir}", ex);
            throw;
        }
    }

    /// <summary>扫描全部数据源：Pic（分类快照，返回）+ Video（按月统计）+ Emoji（全递归统计）。</summary>
    public static async Task<List<MonthScanResult>> ScanAllSourcesAsync(
        string dataRoot, string dbPath,
        IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        var totalWatch = Stopwatch.StartNew();
        var picRoot = Path.Combine(dataRoot, "Pic");
        var videoRoot = Path.Combine(dataRoot, "Video");
        var emojiRoot = Path.Combine(dataRoot, "Emoji");
        AppLog.Info("扫描", $"全源扫描开始：数据根={dataRoot}，数据库={dbPath}，CPU={Environment.ProcessorCount}");

        List<MonthScanResult> picSnapshot = new();
        progress?.Report(new ProgressInfo("扫描", 0, 0, "正在准备图片扫描…"));
        try
        {
            var picWatch = Stopwatch.StartNew();
            if (Directory.Exists(picRoot))
            {
                picSnapshot = await ScanAllAsync(picRoot, null, dbPath, progress, ct).ConfigureAwait(false);
            }
            else
            {
                AppLog.Warn("扫描", $"跳过图片扫描：目录不存在 {picRoot}");
                progress?.Report(new ProgressInfo("扫描", 0, 0, "未找到 Pic 目录，已跳过"));
            }
            picWatch.Stop();
            AppLog.Info("扫描", $"图片阶段耗时 {picWatch.Elapsed.TotalSeconds:F2}s");

            progress?.Report(new ProgressInfo("统计视频", 0, 0, "正在统计视频目录…"));
            if (Directory.Exists(videoRoot))
                await ScanDataSourceStatsAsync(videoRoot, "video", dbPath, progress, ct).ConfigureAwait(false);
            else
            {
                AppLog.Warn("扫描", $"跳过视频统计：目录不存在 {videoRoot}");
                progress?.Report(new ProgressInfo("统计视频", 0, 0, "未找到 Video 目录，已跳过"));
            }

            progress?.Report(new ProgressInfo("统计表情", 0, 0, "正在统计表情目录…"));
            if (Directory.Exists(emojiRoot))
                await ScanDataSourceStatsAsync(emojiRoot, "emoji", dbPath, progress, ct).ConfigureAwait(false);
            else
            {
                AppLog.Warn("扫描", $"跳过表情统计：目录不存在 {emojiRoot}");
                progress?.Report(new ProgressInfo("统计表情", 0, 0, "未找到 Emoji 目录，已跳过"));
            }

            totalWatch.Stop();
            AppLog.Info("扫描", $"全源扫描完成：图片月份={picSnapshot.Count}，总耗时={totalWatch.Elapsed.TotalSeconds:F2}s");
            return picSnapshot;
        }
        catch (OperationCanceledException)
        {
            AppLog.Warn("扫描", $"全源扫描已取消：总耗时 {totalWatch.Elapsed.TotalSeconds:F2}s");
            throw;
        }
        catch (Exception ex)
        {
            AppLog.Error("扫描", $"全源扫描失败：总耗时 {totalWatch.Elapsed.TotalSeconds:F2}s", ex);
            throw;
        }
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        var value = (double)bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{bytes} B" : $"{value:F2} {units[unit]}";
    }
}
