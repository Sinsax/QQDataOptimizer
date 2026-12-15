namespace QQDataOptimizer.Services;

public record PromoteResult(int Promoted, int Skipped, List<string> Failed, long CopiedBytes = 0);

/// <summary>
/// promote：把无 Ori 基名的最高画质变体复制/移动到 Ori。
/// 先按候选文件的实际像素面积选最大（同面积取字节数更大），尺寸读不到才回退到 order；
/// 不再盲信历史默认顺序 0,720,198（真实数据中 _720 分辨率高于 _0）。
/// </summary>
public static class PromoteService
{
    public static async Task<PromoteResult> PromoteAsync(
        string picRoot,
        IReadOnlyList<MonthScanResult> results,
        IReadOnlyList<string> order,
        bool useMove,
        IProgress<ProgressInfo>? progress,
        CancellationToken ct)
    {
        var promoted = 0;
        var skipped = 0;
        var failed = new List<string>();
        var copiedBytes = 0L;
        var totalBases = results.Sum(r => r.KeepVariants.Count);
        var done = 0;

        await Task.Run(() =>
        {
            foreach (var r in results)
            {
                var oDir = Path.Combine(picRoot, r.Month, "Ori");
                Directory.CreateDirectory(oDir);

                foreach (var kv in r.KeepVariants)
                {
                    var baseName = kv.Key;
                    var variants = kv.Value;
                    ct.ThrowIfCancellationRequested();
                    done++;

                    var chosenKey = ChooseVariantKey(variants, order);
                    if (chosenKey is null)
                        continue;
                    var src = variants[chosenKey].Path;

                    var dst = Path.Combine(oDir, baseName + Path.GetExtension(src).ToLowerInvariant());
                    if (File.Exists(dst))
                    {
                        skipped++;
                        continue;
                    }
                    try
                    {
                        if (useMove)
                        {
                            File.Move(src, dst);
                        }
                        else
                        {
                            File.Copy(src, dst, overwrite: false);
                            copiedBytes += variants[chosenKey].Size; // 复制会新增占用，用于空间汇报
                        }
                        promoted++;
                    }
                    catch (Exception ex)
                    {
                        failed.Add($"{src} -> {dst}（{ex.Message}）");
                    }

                    if (done % 100 == 0)
                        progress?.Report(new ProgressInfo("promote", done, totalBases));
                }
            }
        }, ct);

        progress?.Report(new ProgressInfo("promote", done, totalBases));
        return new PromoteResult(promoted, skipped, failed, copiedBytes);
    }

    /// <summary>
    /// 选最高画质变体：
    /// 1) 只比较档位键（如 _0/_720/_198），不把 plain 或普通文件当缩略图档位；
    /// 2) 读取实际图片头，像素面积最大者优先，面积相同取更大文件；
    /// 3) 全部尺寸不可读（损坏/未知格式）时，按配置的 order 回退。
    /// </summary>
    internal static string? ChooseVariantKey(
        IReadOnlyDictionary<string, FileEntry> variants,
        IReadOnlyList<string> order)
    {
        var orderRank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < order.Count; i++)
        {
            var key = NormalizeOrderKey(order[i]);
            if (!orderRank.ContainsKey(key))
                orderRank[key] = i;
        }

        string? bestKey = null;
        long bestArea = -1;
        long bestBytes = -1;
        var bestRank = int.MaxValue;

        foreach (var kv in variants)
        {
            var key = kv.Key;
            var entry = kv.Value;
            if (key.Length == 0 || key[0] != '_')
                continue;
            if (!ImageHeader.TryReadDimensions(entry.Path, out var width, out var height))
                continue;

            var area = (long)width * height;
            var rank = orderRank.TryGetValue(key, out var r) ? r : int.MaxValue - 1;
            var better = bestKey is null
                || area > bestArea
                || (area == bestArea && entry.Size > bestBytes)
                || (area == bestArea && entry.Size == bestBytes && rank < bestRank)
                || (area == bestArea && entry.Size == bestBytes && rank == bestRank
                    && string.CompareOrdinal(key, bestKey) < 0);
            if (!better)
                continue;

            bestKey = key;
            bestArea = area;
            bestBytes = entry.Size;
            bestRank = rank;
        }

        if (bestKey is not null)
            return bestKey;

        // 无法读取任何尺寸：保持旧版可预期的行为，按调用方传入的档位顺序回退。
        foreach (var token in order)
        {
            var key = NormalizeOrderKey(token);
            if (variants.ContainsKey(key))
                return key;
        }
        return null;
    }

    private static string NormalizeOrderKey(string value)
    {
        var trimmed = value.Trim();
        return trimmed.Length > 0 && trimmed[0] == '_' ? trimmed : "_" + trimmed;
    }

    /// <summary>复核：统计仍无 Ori 的基名数。</summary>
    public static (int Before, int After) Verify(string picRoot, IReadOnlyList<MonthScanResult> results)
    {
        var before = 0;
        var after = 0;
        foreach (var r in results)
        {
            before += r.KeepVariants.Count;
            var oDir = Path.Combine(picRoot, r.Month, "Ori");
            var oriBases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(oDir))
            {
                foreach (var name in Directory.EnumerateFiles(oDir))
                {
                    if (Constants.KnownExts.Contains(Path.GetExtension(name)))
                        oriBases.Add(Path.GetFileNameWithoutExtension(name));
                }
            }
            after += r.KeepVariants.Keys.Count(b => !oriBases.Contains(b));
        }
        return (before, after);
    }
}
