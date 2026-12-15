using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace QQDataOptimizer.Services;

public record DedupGroup(long Size, string Primary, List<FileEntry> Links);

public record DedupReport(
    int Groups, int DupCount, long DupBytes, int CacheHits, int Hashed, List<DedupGroup> GroupList);

public record DedupResult(
    int Linked, int AlreadyLinked, List<string> Failed, int MissingAfter, int NlinkMulti, long LinkedBytes = 0);

/// <summary>内容级去重：增量哈希 + 分组 + NTFS 硬链接（与 Python 版逻辑一致）。</summary>
public static class DedupService
{
    public const double MtimeTolerance = 1e-6;

    public static List<string> ResolveScope(string picRoot, string scope)
    {
        var months = PicScanner.ListMonths(picRoot, null);
        var ntData = Path.GetDirectoryName(picRoot) ?? string.Empty;
        var dirs = new List<string>();
        foreach (var s in TextUtil.SplitTrimmed(scope, ','))
        {
            switch (s)
            {
                case "ori":
                    dirs.AddRange(months.Select(m => Path.Combine(picRoot, m, "Ori")));
                    break;
                case "emoji":
                    dirs.Add(Path.Combine(ntData, "Emoji"));
                    break;
                case "video":
                    dirs.Add(Path.Combine(ntData, "Video"));
                    break;
                case "all":
                    dirs.AddRange(months.Select(m => Path.Combine(picRoot, m, "Ori")));
                    dirs.Add(Path.Combine(ntData, "Emoji"));
                    dirs.Add(Path.Combine(ntData, "Video"));
                    break;
                default:
                    dirs.Add(s);
                    break;
            }
        }
        return dirs.Where(Directory.Exists).ToList();
    }

    private static List<FileEntry> CollectFiles(IEnumerable<string> dirs, CancellationToken ct)
    {
        var files = new List<FileEntry>();
        foreach (var d in dirs)
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(d)) continue;
            foreach (var path in Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    continue;
                var fi = new FileInfo(path);
                files.Add(new FileEntry(path, fi.Length, fi.LastWriteTimeUtc, GetLinkCount(path)));
            }
        }
        return files;
    }

    private static string Md5File(string path)
    {
        using var fs = File.OpenRead(path);
        using var md5 = MD5.Create();
        return BitConverter.ToString(md5.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
    }

    /// <summary>扫描并分组，返回报告；哈希结果写入缓存。分组供后续 execute 使用。</summary>
    public static async Task<DedupReport> ScanAsync(
        HashCacheDb db,
        IReadOnlyList<string> dirs,
        long minSize,
        int threads,
        IProgress<ProgressInfo>? progress,
        CancellationToken ct)
    {
        var scanWatch = Stopwatch.StartNew();
        var files = CollectFiles(dirs, ct);
        AppLog.Info("去重", $"文件收集完成：目录={dirs.Count}，文件={files.Count:N0}，耗时={scanWatch.Elapsed.TotalSeconds:F2}s");
        var cacheWatch = Stopwatch.StartNew();
        var cache = db.LoadAll();
        ct.ThrowIfCancellationRequested();
        AppLog.Info("去重", $"缓存载入完成：记录={cache.Count:N0}，耗时={cacheWatch.Elapsed.TotalSeconds:F2}s");

        var md5Map = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var toHash = new List<FileEntry>();
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            if (cache.TryGetValue(f.Path, out var c)
                && c.Size == f.Size
                && Math.Abs(c.Mtime - f.LastWriteUtc.ToUnixSeconds()) < MtimeTolerance)
            {
                md5Map[f.Path] = c.Md5;
            }
            else
            {
                toHash.Add(f);
            }
        }

        AppLog.Info("去重", $"缓存比对完成：命中={files.Count - toHash.Count:N0}，待哈希={toHash.Count:N0}，线程={threads}，耗时={scanWatch.Elapsed.TotalSeconds:F2}s");
        if (toHash.Count > 0)
        {
            var hashWatch = Stopwatch.StartNew();
            var done = 0;
            await Task.Run(() =>
            {
                Parallel.ForEach(toHash, new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Max(1, threads),
                    CancellationToken = ct,
                }, file =>
                {
                    md5Map[file.Path] = Md5File(file.Path);
                    var d = Interlocked.Increment(ref done);
                    if (d % 5000 == 0)
                        progress?.Report(new ProgressInfo("hash", d, toHash.Count));
                });
            }, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            progress?.Report(new ProgressInfo("hash", toHash.Count, toHash.Count));
            var writeWatch = Stopwatch.StartNew();
            db.UpdateBatch(toHash.Select(f => (
                f.Path, f.Size,
                f.LastWriteUtc.ToUnixSeconds(),
                md5Map[f.Path])));
            AppLog.Info("去重", $"新哈希完成：数量={toHash.Count:N0}，哈希耗时={hashWatch.Elapsed.TotalSeconds:F2}s，写缓存耗时={writeWatch.Elapsed.TotalSeconds:F2}s");
        }

        var groupWatch = Stopwatch.StartNew();
        var groups = new List<DedupGroup>();
        var dupCount = 0;
        long dupBytes = 0;
        foreach (var sizeGroup in files
                     .Where(f => f.Size >= minSize)
                     .GroupBy(f => f.Size)
                     .Where(g => g.Count() > 1))
        {
            ct.ThrowIfCancellationRequested();
            foreach (var md5Group in sizeGroup
                         .GroupBy(f => md5Map[f.Path])
                         .Where(g => g.Count() > 1))
            {
                ct.ThrowIfCancellationRequested();
                var sorted = md5Group.OrderBy(f => f.LastWriteUtc).ToList();
                var links = sorted.Skip(1).ToList();
                groups.Add(new DedupGroup(sizeGroup.Key, sorted[0].Path, links));
                dupCount += links.Count;
                dupBytes += sizeGroup.Key * (long)links.Count;
            }
        }

        AppLog.Info("去重", $"分组完成：组数={groups.Count:N0}，副本={dupCount:N0}，可释放={dupBytes}B，分组耗时={groupWatch.Elapsed.TotalSeconds:F2}s，扫描总耗时={scanWatch.Elapsed.TotalSeconds:F2}s");
        return new DedupReport(groups.Count, dupCount, dupBytes,
            files.Count - toHash.Count, toHash.Count, groups);
    }

    /// <summary>执行硬链接：安全三步骤 Move -> Link -> Delete，失败回滚。</summary>
    public static async Task<DedupResult> ExecuteAsync(
        HashCacheDb db,
        IReadOnlyList<DedupGroup> groups,
        IProgress<ProgressInfo>? progress,
        CancellationToken ct)
    {
        var linked = 0;
        var already = 0;
        var failed = new List<string>();
        var linkedBytes = 0L;
        var total = groups.Sum(g => g.Links.Count);
        var done = 0;
        var mtimeUpdates = new List<(string Path, long Size, double Mtime)>();

        var execWatch = Stopwatch.StartNew();
        await Task.Run(() =>
        {
            foreach (var group in groups)
            {
                foreach (var link in group.Links)
                {
                    ct.ThrowIfCancellationRequested();
                    done++;

                    var idPrimary = GetFileId(group.Primary);
                    if (idPrimary != 0 && idPrimary == GetFileId(link.Path))
                    {
                        already++;
                        progress?.Report(new ProgressInfo("link", done, total));
                        continue;
                    }

                    var tmp = link.Path + ".qqdedup.tmp";
                    try
                    {
                        File.Move(link.Path, tmp);
                    }
                    catch (Exception ex)
                    {
                        failed.Add($"{link.Path}（rename 失败：{ex.Message}）");
                        progress?.Report(new ProgressInfo("link", done, total));
                        continue;
                    }
                    try
                    {
                        if (!CreateHardLinkW(link.Path, group.Primary, IntPtr.Zero))
                        {
                            // P/Invoke bool 返回失败不抛异常：必须回滚 tmp，否则唯一副本被误删
                            try { File.Move(tmp, link.Path); } catch { /* 回滚失败 */ }
                            failed.Add($"{link.Path}（link 失败：Win32 {Marshal.GetLastWin32Error()}）");
                            progress?.Report(new ProgressInfo("link", done, total));
                            continue;
                        }
                    }
                    catch (Exception ex)
                    {
                        try { File.Move(tmp, link.Path); } catch { /* 回滚失败 */ }
                        failed.Add($"{link.Path}（link 失败：{ex.Message}）");
                        progress?.Report(new ProgressInfo("link", done, total));
                        continue;
                    }
                    try
                    {
                        File.Delete(tmp);
                    }
                    catch (Exception ex)
                    {
                        failed.Add($"{link.Path}（tmp 清理失败：{ex.Message}）");
                        progress?.Report(new ProgressInfo("link", done, total));
                        continue;
                    }

                    linked++;
                    linkedBytes += group.Size; // 新硬链接把重复副本指向同一份数据，实际释放副本大小
                    var st = new FileInfo(group.Primary);
                    mtimeUpdates.Add((link.Path, st.Length, st.LastWriteTimeUtc.ToUnixSeconds()));

                    if (done % 100 == 0)
                        progress?.Report(new ProgressInfo("link", done, total));
                }
            }
        }, ct).ConfigureAwait(false);

        if (mtimeUpdates.Count > 0)
            db.UpdateMtimeBatch(mtimeUpdates);

        progress?.Report(new ProgressInfo("link", done, total));
        AppLog.Info("去重", $"硬链接阶段完成：链接={linked:N0}，已链接={already:N0}，失败={failed.Count:N0}，本次新释放={linkedBytes:N0}B，mtime更新={mtimeUpdates.Count:N0}，耗时={execWatch.Elapsed.TotalSeconds:F2}s");
        return new DedupResult(linked, already, failed, 0, 0, linkedBytes);
    }

    /// <summary>复核：原文件名存在性 + 硬链接数统计。</summary>
    public static (int Missing, int NlinkMulti) Verify(IReadOnlyList<string> dirs)
    {
        var missing = 0;
        var nlinkMulti = 0;
        foreach (var d in dirs)
        {
            foreach (var path in Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))
            {
                try
                {
                    if (!File.Exists(path))
                        missing++;
                    else if (GetLinkCount(path) > 1)
                        nlinkMulti++;
                }
                catch (Exception)
                {
                    // 忽略竞态
                }
            }
        }
        return (missing, nlinkMulti);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLinkW(
        string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(
        Microsoft.Win32.SafeHandles.SafeFileHandle hFile,
        out ByHandleFileInformation lpFileInformation);

    /// <summary>获取文件标识（卷序列号+文件索引），用于判断两路径是否同一文件。</summary>
    private static ulong GetFileId(string path)
    {
        try
        {
            using var fs = new FileStream(path,
                FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (!GetFileInformationByHandle(fs.SafeFileHandle, out var info))
                return 0;
            return ((ulong)info.VolumeSerialNumber << 32) | ((ulong)info.FileIndexHigh << 16) | info.FileIndexLow;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>获取文件硬链接数。</summary>
    private static int GetLinkCount(string path)
    {
        try
        {
            using var fs = new FileStream(path,
                FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return GetFileInformationByHandle(fs.SafeFileHandle, out var info) ? (int)info.NumberOfLinks : 0;
        }
        catch
        {
            return 0;
        }
    }
}

internal static class DateTimeExtensions
{
    public static double ToUnixSeconds(this DateTime utc)
        => utc.Subtract(new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
}
