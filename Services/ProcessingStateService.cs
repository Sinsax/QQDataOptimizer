using System.Text.RegularExpressions;

namespace QQDataOptimizer.Services;

/// <summary>当前扫描快照之后的三种处理完成情况（来自数据库 ops_log，失败数&gt;0 不计为完成）。</summary>
public sealed record ProcessingState(
    bool HasHistory,
    DateTime? LatestScanAt,
    DateTime? LastOptimizationAt,
    string? LastAction,
    bool CleanDoneAfterScan,
    bool PromoteDoneAfterScan,
    bool DedupDoneAfterScan,
    bool ImageProcessedAfterScan = false,
    bool EmojiProcessedAfterScan = false,
    bool VideoProcessedAfterScan = false)
{
    public static ProcessingState Empty { get; } = new(false, null, null, null, false, false, false);

    public bool AllThreeDone => CleanDoneAfterScan && PromoteDoneAfterScan && DedupDoneAfterScan;
    public int CompletedAfterScanCount => (CleanDoneAfterScan ? 1 : 0) + (PromoteDoneAfterScan ? 1 : 0) + (DedupDoneAfterScan ? 1 : 0);

    public string CompletedLabels
    {
        get
        {
            var labels = new List<string>();
            if (CleanDoneAfterScan) labels.Add("清理缩略图");
            if (PromoteDoneAfterScan) labels.Add("补回原图");
            if (DedupDoneAfterScan) labels.Add("合并重复文件");
            return labels.Count == 0 ? "无" : string.Join("、", labels);
        }
    }

    public string PendingLabels
    {
        get
        {
            var labels = new List<string>();
            if (!CleanDoneAfterScan) labels.Add("清理缩略图");
            if (!PromoteDoneAfterScan) labels.Add("补回原图");
            if (!DedupDoneAfterScan) labels.Add("合并重复文件");
            return labels.Count == 0 ? "无" : string.Join("、", labels);
        }
    }
}

/// <summary>
/// 读取“当前扫描快照之后三类处理是否都完成”的数据库状态。
/// 依据 data_sources 的最新有效扫描时间 + ops_log 中之后写入、且失败数为 0 的清理/补回/去重记录。
/// 只读取 ops_log 尾部 500 条（正常使用远小于此）。
/// </summary>
public static class ProcessingStateService
{
    private static readonly Regex FailurePattern = new(@"失败\s*(\d+)", RegexOptions.Compiled);

    public static ProcessingState Load(string dbPath, string dataRoot, string picRoot)
    {
        using var db = new HashCacheDb(dbPath);
        var sources = db.LoadDataSources();
        var latestScan = LatestValidScan(sources, dataRoot, picRoot);
        var ops = db.LoadOps(500);
        return Evaluate(ops, latestScan);
    }

    public static ProcessingState Evaluate(IReadOnlyList<HashCacheDb.OpsEntry>? ops, DateTime? latestScanAt)
    {
        ops ??= Array.Empty<HashCacheDb.OpsEntry>();
        // “扫描”也会写入 ops_log 供最近操作展示；优化历史只统计三类处理动作，避免首次扫描后被误判为做过优化。
        var optimizationOps = ops.Where(o => IsOptimizationAction(o.Action)).ToList();
        var latestOp = optimizationOps.Count == 0 ? null : optimizationOps.OrderByDescending(o => o.Time).First();
        if (latestScanAt is null)
            return new ProcessingState(optimizationOps.Count > 0, null, latestOp?.Time, latestOp?.Action, false, false, false);

        var clean = false;
        var promote = false;
        var dedup = false;
        // 文件类型复选框变灰用的“本扫描后已处理过”状态：清理/补回只针对图片；去重按 mode 中的范围覆盖。
        var imageTouched = false;
        var emojiTouched = false;
        var videoTouched = false;
        foreach (var op in ops)
        {
            if (op.Time < latestScanAt.Value)
                continue;
            if (!Succeeded(op.Detail))
                continue;

            if (IsCleanAction(op.Action))
            {
                clean = true;
                imageTouched = true; // 清理缩略图只作用于图片
            }
            else if (IsPromoteAction(op.Action))
            {
                promote = true;
                imageTouched = true; // 补回原图只作用于图片
            }
            else if (IsDedupAction(op.Action))
            {
                dedup = true;
                var (img, emoji, video) = ScopeCoverage(op.Mode);
                imageTouched |= img;
                emojiTouched |= emoji;
                videoTouched |= video;
            }
        }

        return new ProcessingState(optimizationOps.Count > 0, latestScanAt, latestOp?.Time, latestOp?.Action, clean, promote, dedup,
            imageTouched, emojiTouched, videoTouched);
    }

    public static DateTime? LatestValidScan(IReadOnlyDictionary<string, HashCacheDb.DataSourceRow> sources, string dataRoot, string picRoot)
    {
        DateTime? latest = null;
        if (!string.IsNullOrWhiteSpace(picRoot) && sources.TryGetValue("pic", out var pic) && SamePath(pic.Root, picRoot))
            latest = pic.ScannedAt;
        if (!string.IsNullOrWhiteSpace(dataRoot) && sources.TryGetValue("video", out var video)
            && SamePath(video.Root, Path.Combine(dataRoot, "Video")))
        {
            if (latest is null || video.ScannedAt > latest) latest = video.ScannedAt;
        }
        if (!string.IsNullOrWhiteSpace(dataRoot) && sources.TryGetValue("emoji", out var emoji)
            && SamePath(emoji.Root, Path.Combine(dataRoot, "Emoji")))
        {
            if (latest is null || emoji.ScannedAt > latest) latest = emoji.ScannedAt;
        }
        return latest;
    }

    private static bool Succeeded(string detail)
    {
        var match = FailurePattern.Match(detail ?? "");
        return !match.Success || match.Groups[1].Value == "0";
    }

    /// <summary>解析成功去重记录的范围：all 覆盖三类；ori 只图片；emoji/video 分别只对应类型。</summary>
    private static (bool Image, bool Emoji, bool Video) ScopeCoverage(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode))
            return (true, false, false); // 旧记录缺范围时按历史默认“图片”处理
        bool image = false, emoji = false, video = false;
        foreach (var token in mode.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (token.ToLowerInvariant())
            {
                case "all": return (true, true, true);
                case "ori": image = true; break;
                case "emoji": emoji = true; break;
                case "video": video = true; break;
                default: image = true; break; // 自定义目录范围无法对应到 UI 类型，按图片处理
            }
        }
        return (image, emoji, video);
    }

    private static bool IsOptimizationAction(string action)
        => IsCleanAction(action) || IsPromoteAction(action) || IsDedupAction(action);

    private static bool IsCleanAction(string action) => action is "回收站" or "永久删除" or "clean" or "清理";
    private static bool IsPromoteAction(string action) => action is "promote" or "提升";
    private static bool IsDedupAction(string action) => action is "dedup" or "去重";

    private static bool SamePath(string? left, string? right)
        => string.Equals(NormalizePath(left), NormalizePath(right), StringComparison.OrdinalIgnoreCase);

    private static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "";
        try
        {
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return path.Trim().TrimEnd('\\', '/');
        }
    }
}
