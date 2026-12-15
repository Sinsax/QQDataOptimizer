namespace QQDataOptimizer.Services;

public record CleanResult(int Deleted, int Missing, List<string> Failed, long DeletedBytes = 0);

/// <summary>清理：批量回收站删除 / 永久删除（与 Python 版逻辑一致）。</summary>
public static class CleanService
{
    public static async Task<CleanResult> RecycleAsync(
        IReadOnlyList<FileEntry> tasks,
        int batchSize,
        IProgress<ProgressInfo>? progress,
        CancellationToken ct)
    {
        var deleted = 0;
        var missing = 0;
        var failed = new List<string>();
        var deletedBytes = 0L;
        var done = 0;
        var total = tasks.Count;

        await Task.Run(() =>
        {
            for (var i = 0; i < tasks.Count; i += batchSize)
            {
                ct.ThrowIfCancellationRequested();
                var batch = tasks.Skip(i).Take(batchSize).ToList();
                var paths = batch.Select(t => t.Path).ToList();
                var ret = RecycleBinService.SendToRecycleBin(paths);
                if (ret == 0)
                {
                    deleted += batch.Count;
                    deletedBytes += batch.Sum(t => t.Size);
                }
                else
                {
                    foreach (var t in batch)
                    {
                        if (!File.Exists(t.Path))
                        {
                            missing++;
                            continue;
                        }
                        if (RecycleBinService.SendToRecycleBin(new[] { t.Path }) == 0)
                        {
                            deleted++;
                            deletedBytes += t.Size;
                        }
                        else
                            failed.Add(t.Path);
                    }
                }
                done += batch.Count;
                if (done % 500 == 0)
                    progress?.Report(new ProgressInfo("recycle", done, total));
            }
        }, ct);

        progress?.Report(new ProgressInfo("recycle", done, total));
        return new CleanResult(deleted, missing, failed, deletedBytes);
    }

    public static async Task<CleanResult> DeleteAsync(
        IReadOnlyList<FileEntry> tasks,
        IProgress<ProgressInfo>? progress,
        CancellationToken ct)
    {
        var deleted = 0;
        var missing = 0;
        var failed = new List<string>();
        var deletedBytes = 0L;
        var done = 0;
        var total = tasks.Count;

        await Task.Run(() =>
        {
            foreach (var t in tasks)
            {
                ct.ThrowIfCancellationRequested();
                done++;
                if (!File.Exists(t.Path))
                {
                    missing++;
                    continue;
                }
                try
                {
                    File.Delete(t.Path);
                    deleted++;
                    deletedBytes += t.Size;
                }
                catch (Exception ex)
                {
                    failed.Add($"{t.Path}（{ex.Message}）");
                }
                if (done % 500 == 0)
                    progress?.Report(new ProgressInfo("delete", done, total));
            }
        }, ct);

        progress?.Report(new ProgressInfo("delete", done, total));
        return new CleanResult(deleted, missing, failed, deletedBytes);
    }

    /// <summary>复核：统计各月 Thumb 剩余数，与预期（keep 数）比对。</summary>
    public static List<(string Month, bool Ok, int Remain, int Expected)> VerifyRemaining(
        string picRoot, IReadOnlyList<MonthScanResult> results)
    {
        var output = new List<(string, bool, int, int)>();
        foreach (var r in results)
        {
            var tDir = Path.Combine(picRoot, r.Month, "Thumb");
            var remain = Directory.Exists(tDir)
                ? Directory.EnumerateFiles(tDir).Count()
                : 0;
            output.Add((r.Month, remain == r.Keep.Count, remain, r.Keep.Count));
        }
        return output;
    }
}
