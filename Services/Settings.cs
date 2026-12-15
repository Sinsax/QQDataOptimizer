using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace QQDataOptimizer.Services;

/// <summary>应用配置（等价于 Python 版文件头配置区），JSON 持久化到 %LOCALAPPDATA%\QQDataOptimizer\settings.json。</summary>
public sealed class Settings
{
    public string DataRoot { get; set; } = "";
    public string PicRoot { get; set; } = "";
    public string Months { get; set; } = "";
    public int BatchSize { get; set; } = 1000;

    /// <summary>默认最高画质档位：_720（实测 1280px 级）> _0（648px 级）> _198（198px 级）。</summary>
    public const string RecommendedPromoteOrder = "720,0,198";

    private string _promoteOrder = RecommendedPromoteOrder;

    /// <summary>
    /// 档位顺序。旧版本默认的 0,720,198 会在这里自动迁移为 720,0,198；
    /// 其他自定义值原样保留（PromoteService 仍会优先按实际像素面积选最高画质）。
    /// </summary>
    public string PromoteOrder
    {
        get => _promoteOrder;
        set => _promoteOrder = NormalizePromoteOrder(value);
    }

    private static string NormalizePromoteOrder(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return RecommendedPromoteOrder;

        var trimmed = value.Trim();
        var parts = trimmed.Split(',');
        for (var i = 0; i < parts.Length; i++)
            parts[i] = parts[i].Trim();
        parts = parts.Where(p => p.Length > 0).ToArray();
        if (parts.Length == 0)
            return RecommendedPromoteOrder;

        // 只迁移旧默认值；用户自定义顺序保留。
        if (parts.Length == 3 && parts[0] == "0" && parts[1] == "720" && parts[2] == "198")
            return RecommendedPromoteOrder;
        return trimmed;
    }

    public long DedupMinSize { get; set; } = 4096;
    public int DedupThreads { get; set; } = 8;
    public string DbPath { get; set; } = "";

    public static string DefaultConfigDir
    {
        get
        {
            var overrideDir = Environment.GetEnvironmentVariable("QQDATAOPTIMIZER_CONFIG_DIR");
            if (!string.IsNullOrWhiteSpace(overrideDir))
                return overrideDir;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QQDataOptimizer");
        }
    }

    /// <summary>解析数据根目录：优先 DataRoot，否则从 PicRoot 推导（nt_data）。</summary>
    public string ResolveDataRoot()
    {
        if (!string.IsNullOrWhiteSpace(DataRoot))
            return DataRoot;
        if (!string.IsNullOrWhiteSpace(PicRoot))
            return Path.GetDirectoryName(PicRoot.TrimEnd('\\', '/')) ?? "";
        return "";
    }

    /// <summary>解析 Pic 数据源目录：DataRoot\Pic，兼容旧 PicRoot。</summary>
    public string ResolvePicRoot()
    {
        var data = ResolveDataRoot();
        if (!string.IsNullOrWhiteSpace(data))
            return Path.Combine(data, "Pic");
        return PicRoot;
    }

    public string ResolveDbPath()
    {
        if (!string.IsNullOrWhiteSpace(DbPath))
            return DbPath;
        var dir = DefaultConfigDir;
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "QQDataOptimizer.db");
    }

    public static Settings Load()
    {
        try
        {
            var file = Path.Combine(DefaultConfigDir, "settings.json");
            if (!File.Exists(file))
                return new Settings();

            using var stream = File.OpenRead(file);
            var serializer = new DataContractJsonSerializer(typeof(SettingsDto));
            var dto = serializer.ReadObject(stream) as SettingsDto;
            if (dto is null)
                return new Settings();

            return new Settings
            {
                DataRoot = dto.DataRoot ?? "",
                PicRoot = dto.PicRoot ?? "",
                Months = dto.Months ?? "",
                BatchSize = dto.BatchSize,
                PromoteOrder = dto.PromoteOrder ?? RecommendedPromoteOrder,
                DedupMinSize = dto.DedupMinSize,
                DedupThreads = dto.DedupThreads,
                DbPath = dto.DbPath ?? "",
            };
        }
        catch
        {
            // 配置损坏则用默认值
        }
        return new Settings();
    }

    public void Save()
    {
        var dir = DefaultConfigDir;
        Directory.CreateDirectory(dir);
        var dto = new SettingsDto
        {
            DataRoot = DataRoot,
            PicRoot = PicRoot,
            Months = Months,
            BatchSize = BatchSize,
            PromoteOrder = PromoteOrder,
            DedupMinSize = DedupMinSize,
            DedupThreads = DedupThreads,
            DbPath = DbPath,
        };
        using var stream = File.Create(Path.Combine(dir, "settings.json"));
        new DataContractJsonSerializer(typeof(SettingsDto)).WriteObject(stream, dto);
    }

    [DataContract]
    private sealed class SettingsDto
    {
        [DataMember] public string? DataRoot { get; set; }
        [DataMember] public string? PicRoot { get; set; }
        [DataMember] public string? Months { get; set; }
        [DataMember] public int BatchSize { get; set; } = 1000;
        [DataMember] public string? PromoteOrder { get; set; }
        [DataMember] public long DedupMinSize { get; set; } = 4096;
        [DataMember] public int DedupThreads { get; set; } = 8;
        [DataMember] public string? DbPath { get; set; }
    }
}
