namespace QQDataOptimizer.Services;

/// <summary>net48 兼容的字符串拆分工具（等价于 StringSplitOptions.TrimEntries）。</summary>
internal static class TextUtil
{
    public static string[] SplitTrimmed(string? value, char separator)
    {
        if (string.IsNullOrEmpty(value))
            return Array.Empty<string>();
        var parts = value.Split(separator);
        var list = new List<string>(parts.Length);
        foreach (var part in parts)
        {
            var trimmed = part.Trim();
            if (trimmed.Length > 0)
                list.Add(trimmed);
        }
        return list.ToArray();
    }
}
