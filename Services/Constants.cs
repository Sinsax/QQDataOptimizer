using System.Text.RegularExpressions;

namespace QQDataOptimizer.Services;

/// <summary>全局常量与公共小工具。</summary>
public static class Constants
{
    public const string SuffixPattern = @"_(\d+)\.(png|jpg|jpeg|gif|webp|bmp|suf)$";

    public static readonly HashSet<string> KnownExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".suf",
    };

    public static readonly Regex SuffixRegex = new(
        SuffixPattern, RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static readonly Regex MonthRegex = new(@"^\d{4}-\d{2}$", RegexOptions.Compiled);

    public static string GetBaseName(string fileName)
        => SuffixRegex.Replace(fileName, string.Empty);
}
