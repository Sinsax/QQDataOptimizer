using System.IO.Enumeration;

namespace QQDataOptimizer.Services;

public record FileEntry(string Path, long Size, DateTime LastWriteUtc, long NLink);

public record MonthScanResult(
    string Month,
    int OriCount,
    List<FileEntry> Safe,
    List<FileEntry> Keep,
    Dictionary<string, Dictionary<string, FileEntry>> KeepVariants,
    long SafeBytes,
    long KeepBytes);

/// <summary>扫描 Pic 根目录：月份发现、Ori 基名集合、Thumb 分类（与 Python 版逻辑一致）。</summary>
public static class PicScanner
{
    /// <summary>列出 Pic 根下 YYYY-MM 月份目录。</summary>
    public static List<string> ListMonths(string picRoot, IEnumerable<string>? only = null)
    {
        var all = Directory.GetDirectories(picRoot)
            .Select(Path.GetFileName)
            .Where(n => n is not null && Constants.MonthRegex.IsMatch(n))
            .Select(n => n!)
            .OrderBy(n => n)
            .ToList();

        if (only is null)
            return all;

        var set = new HashSet<string>(all, StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var m in only)
        {
            if (set.Contains(m))
                result.Add(m);
        }
        return result;
    }

    private static FileEntry ToEntry(ref FileSystemEntry entry)
        => new(entry.ToFullPath(), entry.Length, entry.LastWriteTimeUtc.UtcDateTime, 1);

    /// <summary>枚举 Ori 一级文件，收集已知扩展名的基名；FileSystemEnumerable 直接带出目录项信息，避免逐文件 new FileInfo。</summary>
    private static HashSet<string> CollectOriBases(string oriDir)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(oriDir))
            return set;

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = true,
            AttributesToSkip = 0,
        };
        var files = new FileSystemEnumerable<string>(oriDir,
            (ref FileSystemEntry entry) => Path.GetFileNameWithoutExtension(entry.FileName).ToString(),
            options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                !entry.IsDirectory && Constants.KnownExts.Contains(Path.GetExtension(entry.FileName).ToString()),
        };
        foreach (var baseName in files)
            set.Add(baseName);
        return set;
    }

    public static MonthScanResult ScanMonth(string picRoot, string month)
    {
        var oDir = Path.Combine(picRoot, month, "Ori");
        var tDir = Path.Combine(picRoot, month, "Thumb");

        var oriBases = CollectOriBases(oDir);
        var safe = new List<FileEntry>();
        var keep = new List<FileEntry>();
        var keepVariants = new Dictionary<string, Dictionary<string, FileEntry>>(StringComparer.OrdinalIgnoreCase);
        long safeBytes = 0, keepBytes = 0;

        if (Directory.Exists(tDir))
        {
            // 一次目录枚举同时拿到路径、大小、mtime；不再对每个文件做 FileInfo 额外系统调用。
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = false,
                IgnoreInaccessible = true,
                AttributesToSkip = 0,
            };
            var files = new FileSystemEnumerable<FileEntry>(tDir, ToEntry, options)
            {
                ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory,
            };
            foreach (var entry in files)
            {
                var path = entry.Path;
                if (!Constants.KnownExts.Contains(Path.GetExtension(path)))
                {
                    keep.Add(entry);
                    keepBytes += entry.Size;
                    continue;
                }
                var name = Path.GetFileName(path);
                var baseName = Constants.GetBaseName(name);
                if (oriBases.Contains(baseName))
                {
                    safe.Add(entry);
                    safeBytes += entry.Size;
                }
                else
                {
                    keep.Add(entry);
                    keepBytes += entry.Size;
                    var match = Constants.SuffixRegex.Match(name);
                    var variant = match.Success ? "_" + match.Groups[1].Value : "plain";
                    if (!keepVariants.TryGetValue(baseName, out var d))
                    {
                        d = new Dictionary<string, FileEntry>(StringComparer.OrdinalIgnoreCase);
                        keepVariants[baseName] = d;
                    }
                    d[variant] = entry;
                }
            }
        }

        return new MonthScanResult(month, oriBases.Count, safe, keep, keepVariants, safeBytes, keepBytes);
    }
}
