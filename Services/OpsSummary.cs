using QQDataOptimizer.Common;

namespace QQDataOptimizer.Services;

/// <summary>把扫描统计格式化成一条可写入 ops_log / 右侧“最近操作”的说明。</summary>
public static class OpsSummary
{
    public static string BuildScanDetail(IReadOnlyDictionary<string, HashCacheDb.DataSourceRow> sources)
    {
        var parts = new List<string>();
        long files = 0, size = 0;
        foreach (var (scope, label) in new[] { ("pic", "图片"), ("video", "视频"), ("emoji", "表情") })
        {
            if (!sources.TryGetValue(scope, out var row))
                continue;
            parts.Add($"{label} {row.Files:N0} 个");
            files += row.Files;
            size += row.Size;
        }
        if (parts.Count == 0)
            return "没有数据源统计";
        return $"{string.Join(" / ", parts)} · 共 {files:N0} 个文件 / {UiFormat.Bytes(size)}";
    }
}
