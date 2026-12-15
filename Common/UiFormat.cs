using System.Globalization;

namespace QQDataOptimizer.Common;

/// <summary>UI 格式化小工具。</summary>
public static class UiFormat
{
    /// <summary>字节数转人类可读（B/KB/MB/GB/TB，保留 2 位小数）。</summary>
    public static string Bytes(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        var v = (double)bytes;
        var i = 0;
        while (v >= 1024 && i < units.Length - 1)
        {
            v /= 1024;
            i++;
        }
        return i == 0
            ? $"{bytes} {units[i]}"
            : $"{v.ToString("0.00", CultureInfo.InvariantCulture)} {units[i]}";
    }

    /// <summary>解析月份输入："2025-11, 2026-01" → 拆分；空/null → 全部（返回 null 表示不过滤）。</summary>
    public static IEnumerable<string>? ParseMonths(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return null;
        var parts = input.Split(',');
        var result = new List<string>();
        foreach (var part in parts)
        {
            var trimmed = part.Trim();
            if (trimmed.Length > 0)
                result.Add(trimmed);
        }
        return result;
    }
}
