using System.Collections.ObjectModel;
using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using QQDataOptimizer.Common;
using QQDataOptimizer.Services;

namespace QQDataOptimizer.Controls;

/// <summary>右侧“最近操作”的一行：时间、类别标题、详尽结果、排序用时间。</summary>
public record OpsLine(string Time, string Title, string Detail, DateTime SortTime);

/// <summary>右侧精简状态栏：扫描状态、各数据源文件数、磁盘空间、最近操作和日志入口。</summary>
public sealed partial class RightPanelControl : UserControl
{
    private const int RecentOpsLimit = 10;
    private readonly DispatcherQueue _dispatcher;
    private int _refreshToken;

    /// <summary>快捷“重新扫描”按钮事件（由 MainWindow 调用单页工作台的 RequestScan）。</summary>
    public event EventHandler? RefreshRequested;

    public RightPanelControl()
    {
        InitializeComponent();
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        Refresh();
    }

    /// <summary>异步刷新全部信息段（数据库、磁盘读取都在后台线程，UI 不阻塞）。</summary>
    public void Refresh()
    {
        var token = ++_refreshToken;
        Task.Run(() =>
        {
            var s = AppState.Settings;
            var dbPath = s.ResolveDbPath();
            string picStatus = "未扫描", emojiStatus = "未扫描", videoStatus = "未扫描";
            string scanHeadline = "尚未扫描";
            string scanDetail = "点击下方「重新扫描」开始";
            string driveText = "—";
            var ops = new ObservableCollection<OpsLine>();

            try
            {
                using var db = new HashCacheDb(dbPath);
                var sources = db.LoadDataSources();
                if (sources.TryGetValue("pic", out var pic))
                    picStatus = $"{pic.Files:N0} 个文件";
                if (sources.TryGetValue("emoji", out var emoji))
                    emojiStatus = $"{emoji.Files:N0} 个文件";
                if (sources.TryGetValue("video", out var video))
                    videoStatus = $"{video.Files:N0} 个文件";

                DateTime? latestScan = null;
                if (sources.Count > 0)
                {
                    latestScan = sources.Values.Max(v => v.ScannedAt);
                    scanHeadline = latestScan.Value.ToString("MM-dd HH:mm");
                    scanDetail = $"最近扫描 · {latestScan.Value:yyyy-MM-dd}";
                }

                // 取足够多的原始操作：每类处理单独一条；最近的一次扫描也作为独立操作显示。
                var rawOps = db.LoadOps(40);
                var lines = rawOps.Select(ToOpsLine).ToList();
                if (latestScan is not null)
                {
                    var hasScanRecord = rawOps.Any(e => IsScanAction(e.Action)
                        && e.Time >= latestScan.Value.AddSeconds(-2)
                        && e.Time <= latestScan.Value.AddSeconds(120));
                    if (!hasScanRecord)
                    {
                        lines.Add(new OpsLine(latestScan.Value.ToString("MM-dd HH:mm"),
                            "扫描数据 · 更新数据库索引",
                            OpsSummary.BuildScanDetail(sources), latestScan.Value));
                    }
                }

                foreach (var line in lines.OrderByDescending(l => l.SortTime).Take(RecentOpsLimit))
                    ops.Add(line);
            }
            catch (Exception ex)
            {
                AppLog.Warn("界面", "刷新右侧状态栏失败", ex);
                scanHeadline = "读取失败";
                scanDetail = "详见日志文件";
                picStatus = emojiStatus = videoStatus = "—";
            }

            try
            {
                var picRoot = s.ResolvePicRoot();
                if (!string.IsNullOrWhiteSpace(picRoot) && Directory.Exists(picRoot))
                {
                    var info = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(picRoot)) ?? "");
                    driveText = UiFormat.Bytes(info.AvailableFreeSpace);
                }
            }
            catch
            {
                driveText = "—";
            }

            // 仅最新一次刷新结果生效，防止连续刷新乱序
            if (token != _refreshToken)
                return;
            _dispatcher.TryEnqueue(() =>
            {
                ScanStateText.Text = scanHeadline;
                ScanDetailText.Text = scanDetail;
                PicStatusText.Text = picStatus;
                EmojiStatusText.Text = emojiStatus;
                VideoStatusText.Text = videoStatus;
                DriveText.Text = driveText;
                OpsList.ItemsSource = ops;
                NoOpsText.Visibility = ops.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            });
        });
    }

    private static bool IsScanAction(string action) => action is "扫描" or "scan";
    private static bool IsCleanAction(string action) => action is "回收站" or "永久删除" or "clean" or "清理";
    private static bool IsPromoteAction(string action) => action is "promote" or "提升";
    private static bool IsDedupAction(string action) => action is "dedup" or "去重";

    /// <summary>把 ops_log 的原始动作/模式/结果拆成人类可读的一行类别标题和详情。</summary>
    private static OpsLine ToOpsLine(HashCacheDb.OpsEntry e)
    {
        string title;
        var detail = string.IsNullOrWhiteSpace(e.Detail) ? "（无结果明细）" : e.Detail;
        if (IsCleanAction(e.Action))
        {
            title = e.Action switch
            {
                "回收站" => "清理缩略图 · 移到回收站",
                "永久删除" => "清理缩略图 · 永久删除",
                _ => "清理缩略图",
            };
            detail = $"{MonthsLabel(e.Mode)} · {detail}";
        }
        else if (IsPromoteAction(e.Action))
        {
            var mode = string.IsNullOrWhiteSpace(e.Mode) ? "自动选最高画质" : e.Mode;
            title = $"补回缺失原图 · {mode}";
        }
        else if (IsDedupAction(e.Action))
        {
            title = $"合并重复文件 · {ScopeLabel(e.Mode)}";
        }
        else if (IsScanAction(e.Action))
        {
            title = "扫描数据 · 更新数据库索引";
        }
        else
        {
            title = string.IsNullOrWhiteSpace(e.Action) ? "操作" : e.Action;
            if (!string.IsNullOrWhiteSpace(e.Mode))
                title += " · " + e.Mode;
        }
        return new OpsLine(e.Time.ToString("MM-dd HH:mm"), title, detail, e.Time);
    }

    private static string MonthsLabel(string mode)
        => string.IsNullOrWhiteSpace(mode) ? "全部月份" : $"月份 {mode.Trim()}";

    private static string ScopeLabel(string scope)
    {
        if (string.IsNullOrWhiteSpace(scope))
            return "范围未记录";
        if (scope.Equals("all", StringComparison.OrdinalIgnoreCase))
            return "全部类型（图片/表情/视频）";
        var labels = new List<string>();
        foreach (var token in scope.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            labels.Add(token.ToLowerInvariant() switch
            {
                "ori" => "图片",
                "emoji" => "表情",
                "video" => "视频",
                "all" => "全部类型",
                _ => token,
            });
        }
        return labels.Count == 0 ? "范围未记录" : string.Join(" + ", labels);
    }

    private void RescanButton_Click(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke(this, EventArgs.Empty);

    private void OpenLogsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = AppLog.LogDirectory;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
            AppLog.Info("界面", $"用户打开日志文件夹：{dir}");
        }
        catch (Exception ex)
        {
            AppLog.Error("界面", "打开日志文件夹失败", ex);
            LogHintText.Text = $"无法打开日志文件夹：{ex.Message}";
        }
    }
}
