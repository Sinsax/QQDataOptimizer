using System.Diagnostics;
using QQDataOptimizer.Common;

namespace QQDataOptimizer.Services;

public record CleanOptions(bool Permanent, string Months, int BatchSize);
public record PromoteOptions(string Order, bool UseMove, string Months);
public record DedupOptions(string Scope, long MinSize, int Threads, bool Rebuild);

public record WorkflowResult(
    CleanResult? Clean, PromoteResult? Promote,
    DedupResult? Dedup, DedupReport? DedupReport,
    List<MonthScanResult> Snapshot,
    List<string>? Failures = null);

/// <summary>一键优化编排：扫描 → 清理 → 提升 → 去重（选中项按序执行，互不阻断）。</summary>
public static class WorkflowService
{
    public static async Task<WorkflowResult> ExecuteAsync(
        string picRoot, string dbPath,
        bool doClean, bool doPromote, bool doDedup,
        CleanOptions? clean, PromoteOptions? promote, DedupOptions? dedup,
        IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        if (!doClean && !doPromote && !doDedup)
            throw new ArgumentException("至少选择一个操作");
        if (string.IsNullOrWhiteSpace(picRoot) || !Directory.Exists(picRoot))
            throw new ArgumentException($"Pic 根目录不存在：{picRoot}");

        var totalWatch = Stopwatch.StartNew();
        var failures = new List<string>();
        AppLog.Info("工作流", $"开始：Pic={picRoot}，清理={doClean}，提升={doPromote}，去重={doDedup}，线程={dedup?.Threads ?? 0}");
        progress?.Report(new ProgressInfo("准备", 0, 0, "正在刷新图片清单…"));
        try
        {
            // 1. 扫描快照（操作前总是自动刷新，保证最新；不覆盖 data_sources 全量统计行）
            var scanWatch = Stopwatch.StartNew();
            var snapshot = await ScanStateService.ScanAllAsync(
                picRoot, UiMonths(clean?.Months, promote?.Months), dbPath, progress, ct,
                updateDataSource: false).ConfigureAwait(false);
            scanWatch.Stop();
            AppLog.Info("工作流", $"预扫描完成：月份={snapshot.Count}，耗时={scanWatch.Elapsed.TotalSeconds:F2}s");

            CleanResult? cleanRet = null;
            PromoteResult? promoteRet = null;
            DedupResult? dedupRet = null;
            DedupReport? dedupReport = null;

            // 2. 清理
            if (doClean && clean is not null)
            {
                var phaseWatch = Stopwatch.StartNew();
                try
                {
                    var safe = snapshot.SelectMany(r => r.Safe).ToList();
                    progress?.Report(new ProgressInfo("clean", 0, safe.Count, clean.Permanent ? "永久删除" : "移到回收站"));
                    AppLog.Info("清理", $"开始：候选={safe.Count:N0}，模式={(clean.Permanent ? "永久删除" : "回收站")}，批次={clean.BatchSize}");
                    cleanRet = clean.Permanent
                        ? await CleanService.DeleteAsync(safe, progress, ct).ConfigureAwait(false)
                        : await CleanService.RecycleAsync(safe, clean.BatchSize, progress, ct).ConfigureAwait(false);
                    using var dbC = await Task.Run(() => new HashCacheDb(dbPath), ct).ConfigureAwait(false);
                    var cleanSize = UiFormat.Bytes(cleanRet.DeletedBytes);
                    dbC.LogOps(clean.Permanent ? "永久删除" : "回收站", clean.Months,
                        $"删除 {cleanRet.Deleted:N0} / 缺失 {cleanRet.Missing:N0} / 失败 {cleanRet.Failed.Count:N0} · {(clean.Permanent ? $"已永久删除 {cleanSize}" : $"移入回收站 {cleanSize}（清空后可释放）")}");
                    await PruneCacheAsync(picRoot, dbPath, "clean", progress, ct).ConfigureAwait(false);
                    phaseWatch.Stop();
                    AppLog.Info("清理", $"完成：删除={cleanRet.Deleted:N0}，缺失={cleanRet.Missing:N0}，失败={cleanRet.Failed.Count:N0}，耗时={phaseWatch.Elapsed.TotalSeconds:F2}s");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failures.Add($"清理失败：{ex.Message}");
                    AppLog.Error("清理", $"阶段失败（耗时 {phaseWatch.Elapsed.TotalSeconds:F2}s）", ex);
                    progress?.Report(new ProgressInfo("清理失败", 0, 0, ex.Message, ProgressState.Failed));
                }
            }

            // 3. 提升
            if (doPromote && promote is not null)
            {
                var phaseWatch = Stopwatch.StartNew();
                try
                {
                    var order = promote.Order.Split(',',
                        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                    if (order.Count == 0)
                        order = Settings.RecommendedPromoteOrder.Split(',').ToList();
                    var total = snapshot.Sum(r => r.KeepVariants.Count);
                    progress?.Report(new ProgressInfo("promote", 0, total, promote.UseMove ? "移动源图" : "复制保留源图"));
                    AppLog.Info("提升", $"开始：候选={total:N0}，顺序={string.Join(",", order)}，模式={(promote.UseMove ? "移动" : "复制")}");
                    promoteRet = await PromoteService.PromoteAsync(
                        picRoot, snapshot, order, promote.UseMove, progress, ct).ConfigureAwait(false);
                    using var dbP = await Task.Run(() => new HashCacheDb(dbPath), ct).ConfigureAwait(false);
                    dbP.LogOps("promote", promote.UseMove ? "移动" : "复制",
                        $"成功 {promoteRet.Promoted:N0} / 跳过 {promoteRet.Skipped:N0} / 失败 {promoteRet.Failed.Count:N0} · {(promote.UseMove ? "移动未新增占用" : $"复制新增占用 {UiFormat.Bytes(promoteRet.CopiedBytes)}")}");
                    await PruneCacheAsync(picRoot, dbPath, "promote", progress, ct).ConfigureAwait(false);
                    phaseWatch.Stop();
                    AppLog.Info("提升", $"完成：成功={promoteRet.Promoted:N0}，跳过={promoteRet.Skipped:N0}，失败={promoteRet.Failed.Count:N0}，耗时={phaseWatch.Elapsed.TotalSeconds:F2}s");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failures.Add($"补回缺失原图失败：{ex.Message}");
                    AppLog.Error("提升", $"阶段失败（耗时 {phaseWatch.Elapsed.TotalSeconds:F2}s）", ex);
                    progress?.Report(new ProgressInfo("提升失败", 0, 0, ex.Message, ProgressState.Failed));
                }
            }

            // 4. 去重（含哈希扫描，两段合并为一段执行）
            if (doDedup && dedup is not null)
            {
                var phaseWatch = Stopwatch.StartNew();
                try
                {
                    // DB 打开（含重建清表）、目录展开、ScanAsync 同步前缀均在线程池，避免阻塞 UI
                    using var dbD = await Task.Run(() => new HashCacheDb(dbPath, dedup.Rebuild), ct).ConfigureAwait(false);
                    var dirs = await Task.Run(() => DedupService.ResolveScope(picRoot, dedup.Scope), ct).ConfigureAwait(false);
                    AppLog.Info("去重", $"开始：范围={dedup.Scope}，目录={dirs.Count}，最小大小={dedup.MinSize}B，线程={dedup.Threads}，重建缓存={dedup.Rebuild}");
                    progress?.Report(new ProgressInfo("dedup", 0, 0, "正在收集文件并比对缓存…"));
                    dedupReport = await Task.Run(() =>
                        DedupService.ScanAsync(dbD, dirs, dedup.MinSize, dedup.Threads, progress, ct), ct).ConfigureAwait(false);
                    AppLog.Info("去重", $"哈希扫描完成：分组={dedupReport.Groups:N0}，副本={dedupReport.DupCount:N0}，可释放={dedupReport.DupBytes}B，缓存命中={dedupReport.CacheHits:N0}，新哈希={dedupReport.Hashed:N0}，耗时={phaseWatch.Elapsed.TotalSeconds:F2}s");
                    progress?.Report(new ProgressInfo("dedup", 0, 0, $"发现 {dedupReport.Groups:N0} 组重复文件，正在合并…"));
                    var linkWatch = Stopwatch.StartNew();
                    dedupRet = await DedupService.ExecuteAsync(dbD, dedupReport.GroupList, progress, ct).ConfigureAwait(false);
                    dbD.LogOps("dedup", dedup.Scope,
                        $"链接 {dedupRet.Linked:N0} / 已链接 {dedupRet.AlreadyLinked:N0} / 失败 {dedupRet.Failed.Count:N0} · 本次新释放 {UiFormat.Bytes(dedupRet.LinkedBytes)} · 累计节省 {UiFormat.Bytes(dedupReport.DupBytes)}");
                    phaseWatch.Stop();
                    AppLog.Info("去重", $"完成：链接={dedupRet.Linked:N0}，已链接={dedupRet.AlreadyLinked:N0}，失败={dedupRet.Failed.Count:N0}，合并耗时={linkWatch.Elapsed.TotalSeconds:F2}s，总耗时={phaseWatch.Elapsed.TotalSeconds:F2}s");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failures.Add($"去重失败：{ex.Message}");
                    AppLog.Error("去重", $"阶段失败（耗时 {phaseWatch.Elapsed.TotalSeconds:F2}s）", ex);
                    progress?.Report(new ProgressInfo("去重失败", 0, 0, ex.Message, ProgressState.Failed));
                }
            }

            totalWatch.Stop();
            AppLog.Info("工作流", $"结束：总耗时={totalWatch.Elapsed.TotalSeconds:F2}s，失败阶段={failures.Count}");
            return new WorkflowResult(cleanRet, promoteRet, dedupRet, dedupReport, snapshot, failures);
        }
        catch (OperationCanceledException)
        {
            AppLog.Warn("工作流", $"已取消：总耗时 {totalWatch.Elapsed.TotalSeconds:F2}s");
            throw;
        }
        catch (Exception ex)
        {
            AppLog.Error("工作流", $"失败：总耗时 {totalWatch.Elapsed.TotalSeconds:F2}s", ex);
            throw;
        }
    }

    private static IEnumerable<string>? UiMonths(string? a, string? b)
        => UiMonthsOf(a) ?? UiMonthsOf(b);

    private static IEnumerable<string>? UiMonthsOf(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return null;
        return input.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    /// <summary>修剪 hash_cache 中已不存在的路径（覆盖 Ori 月份目录 + Emoji + Video）。</summary>
    private static async Task PruneCacheAsync(
        string picRoot, string dbPath, string stage,
        IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        progress?.Report(new ProgressInfo(stage, 0, 0, "正在清理失效缓存记录…"));
        var watch = Stopwatch.StartNew();
        var existing = await Task.Run(() =>
        {
            var dirs = DedupService.ResolveScope(picRoot, "all");
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in dirs)
            {
                ct.ThrowIfCancellationRequested();
                foreach (var f in Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))
                {
                    ct.ThrowIfCancellationRequested();
                    set.Add(f);
                }
            }
            return set;
        }, ct).ConfigureAwait(false);

        ct.ThrowIfCancellationRequested();
        using var db = new HashCacheDb(dbPath);
        var removed = db.PruneMissing(existing);
        watch.Stop();
        AppLog.Info("缓存", $"修剪完成：stage={stage}，现存文件={existing.Count:N0}，移除记录={removed:N0}，耗时={watch.Elapsed.TotalSeconds:F2}s");
        if (removed > 0)
            progress?.Report(new ProgressInfo(stage, 0, 0, $"已清理 {removed:N0} 条失效缓存记录"));
    }
}
