using System.ComponentModel;
using System.Diagnostics;
using QQDataOptimizer.Common;
using QQDataOptimizer.Services;

namespace QQDataOptimizer.Views;

/// <summary>
/// 单页工作台 ViewModel：第 0 步数据位置与扫描 → 第 1 步对象 → 第 2 步操作 → 第 3 步确认执行。
/// 扫描和优化共享同一套忙状态/取消/进度；所有引导文案由当前状态推导，始终告诉用户下一步做什么。
/// </summary>
public sealed class WorkbenchViewModel : TaskViewModelBase
{
    private enum RunOutcome { None, Success, Failed, Cancelled }

    // ---- 数据位置与扫描（原 OverviewViewModel 合并而来） ----
    private string _dataRoot = AppState.Settings.ResolveDataRoot();
    private string _dbPath = AppState.Settings.DbPath;
    private string _dbInfoText = "";
    private bool _isScanned;
    private bool _stateLoaded;
    private string _dataRootHint = "正在检查 QQ 数据文件夹…";
    private bool _showDataRootWarning;
    private string _picCountText = "读取中…";
    private string _videoCountText = "读取中…";
    private string _emojiCountText = "读取中…";
    private string _lastScanShort = "";
    private string _lastScanError = "";
    private bool _isScanning;
    private int _refreshToken;

    // ---- 优化选项 ----
    private bool _processImages = true;
    private bool _processEmoji;
    private bool _processVideo;
    private bool _doClean;
    private bool _doPromote;
    private bool _doDedup = true;
    private int _cleanMode;
    private string _months = AppState.Settings.Months;
    private bool _promoteMove;
    private bool _rebuildCache;
    private string _resultText = "";
    private bool _hasSpaceReport;
    private string _spaceHeadlineAmount = "";
    private string _spaceHeadlineLabel = "";
    private string _spaceHeadlineDetail = "";
    private string _spaceBreakdown = "";
    private string _spaceNetText = "";
    private bool _isOptimizing;
    private RunOutcome _lastRunOutcome;
    private bool _cleanDoneAfterScan;
    private bool _promoteDoneAfterScan;
    private bool _dedupDoneAfterScan;
    private bool _imageProcessedAfterScan;
    private bool _emojiProcessedAfterScan;
    private bool _videoProcessedAfterScan;
    private bool _hasOptimizationHistory;
    private DateTime? _lastOptimizationAt;
    private string? _lastOptimizationAction;
    private bool _isAwaitingConfirmation;

    /// <summary>最近一次扫描快照（CSV 导出使用）。</summary>
    public List<MonthScanResult> Snapshot { get; private set; } = new();

    public WorkbenchViewModel()
    {
        ScanCommand = new AsyncRelayCommand(_ => ScanAsync(), _ => !IsBusy);
        BrowseCommand = new AsyncRelayCommand(async _ => await BrowseAsync());
        BrowseDbCommand = new AsyncRelayCommand(async _ => await BrowseDbAsync());
        ExportCommand = new AsyncRelayCommand(_ => ExportCsvAsync(), _ => !IsBusy && Snapshot.Count > 0);
        OpenLogsCommand = new RelayCommand(_ => OpenLogs());
        ExecuteCommand = new AsyncRelayCommand(_ => ExecuteAsync(), _ => !IsBusy);

        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsBusy))
            {
                OnPropertyChanged(nameof(ExecuteButtonText));
                OnPropertyChanged(nameof(CanEditSettings));
                NotifyScanStateChanged();
            }
            if (e.PropertyName == nameof(CanStartTask))
                OnPropertyChanged(nameof(CanStartSelectedPlan));
        };

        RefreshAll(); // 后台读取已有扫描记录和 DB 信息，不阻塞首屏
    }

    public AsyncRelayCommand ScanCommand { get; }
    public AsyncRelayCommand BrowseCommand { get; }
    public AsyncRelayCommand BrowseDbCommand { get; }
    public AsyncRelayCommand ExportCommand { get; }
    public RelayCommand OpenLogsCommand { get; }
    public AsyncRelayCommand ExecuteCommand { get; }

    /// <summary>检测到已有优化历史时请求界面弹出二次确认；title, message → 是否确认继续。</summary>
    public event Func<string, string, Task<bool>>? ConfirmationRequested;

    // ======================= 第 0 步：数据与扫描 =======================

    public string DataRoot
    {
        get => _dataRoot;
        set
        {
            if (!SetProperty(ref _dataRoot, value))
                return;
            AppState.Settings.DataRoot = _dataRoot;
            AppState.Settings.Save();
            InvalidateScanStateAfterLocationChange();
            RefreshAll();
            AppState.NotifyStateChanged();
        }
    }

    public string DbPath
    {
        get => _dbPath;
        set
        {
            if (!SetProperty(ref _dbPath, value))
                return;
            AppState.Settings.DbPath = _dbPath;
            AppState.Settings.Save();
            InvalidateScanStateAfterLocationChange();
            RefreshAll();
            AppState.NotifyStateChanged();
        }
    }

    public string DataRootHint { get => _dataRootHint; private set => SetProperty(ref _dataRootHint, value); }
    public bool ShowDataRootWarning
    {
        get => _showDataRootWarning;
        private set
        {
            if (SetProperty(ref _showDataRootWarning, value))
                OnPropertyChanged(nameof(ShowDataRootHint));
        }
    }
    public bool ShowDataRootHint => !ShowDataRootWarning;
    public string DbInfoText { get => _dbInfoText; private set => SetProperty(ref _dbInfoText, value); }
    public string LogFolderText => AppLog.LogDirectory;
    public string PicCountText { get => _picCountText; private set => SetProperty(ref _picCountText, value); }
    public string VideoCountText { get => _videoCountText; private set => SetProperty(ref _videoCountText, value); }
    public string EmojiCountText { get => _emojiCountText; private set => SetProperty(ref _emojiCountText, value); }

    public bool IsScanned
    {
        get => _isScanned;
        private set
        {
            if (SetProperty(ref _isScanned, value))
                NotifyScanStateChanged();
        }
    }

    public bool IsScanning
    {
        get => _isScanning;
        private set
        {
            if (SetProperty(ref _isScanning, value))
            {
                OnPropertyChanged(nameof(ScanButtonText));
                OnPropertyChanged(nameof(ScanStatusText));
                NotifyProcessingStateChanged();
            }
        }
    }

    public bool IsOptimizing
    {
        get => _isOptimizing;
        private set
        {
            if (SetProperty(ref _isOptimizing, value))
            {
                OnPropertyChanged(nameof(ExecuteButtonText));
                NotifyGuideChanged();
            }
        }
    }

    public string ScanButtonText => IsScanning ? "正在扫描…" : IsScanned ? "重新扫描" : "扫描全部";
    public string ScanStatusText => IsScanning
        ? "正在扫描…"
        : !_stateLoaded
            ? "读取中…"
            : !string.IsNullOrEmpty(_lastScanError)
                ? "扫描未完成"
                : IsScanned && !string.IsNullOrWhiteSpace(_lastScanShort)
                    ? $"已扫描 · {_lastScanShort}"
                    : "尚未扫描";
    public bool CanEditSettings => !IsBusy;
    public bool CanExportCsv => !IsBusy && Snapshot.Count > 0;
    public bool CanEditOptions => !IsBusy && _stateLoaded && IsScanned;
    public bool CanEditCleanPromote => CanEditOptions && CanUseCleanPromote;
    public bool ShowLockedHint => _stateLoaded && !IsScanned && !IsScanning;

    /// <summary>当前扫描快照之后，清理 / 补回原图 / 合并重复文件三类处理是否都成功完成。</summary>
    public bool AllThreeProcessed => IsScanned && _stateLoaded && _cleanDoneAfterScan && _promoteDoneAfterScan && _dedupDoneAfterScan;

    /// <summary>步骤 0 显示“本次扫描后”的三类处理覆盖情况。</summary>
    public string ProcessingProgressText
    {
        get
        {
            if (!_stateLoaded || !IsScanned) return "";
            if (AllThreeProcessed) return "三种处理均已完成";
            return $"本次扫描后：清理{Mark(_cleanDoneAfterScan)} · 补回{Mark(_promoteDoneAfterScan)} · 去重{Mark(_dedupDoneAfterScan)}";
        }
    }

    private static string Mark(bool done) => done ? "✓" : "–";

    public string ScanButtonHelpText => AllThreeProcessed
        ? "本次扫描后的三类处理均已完成，建议重新扫描刷新数据源统计"
        : "扫描图片、视频与表情的数量和大小；不会修改任何 QQ 文件";

    /// <summary>未扫描 / 扫描中 / 三类处理已完成时高亮「扫描/重新扫描」；扫描后有未完成项时显示为次要按钮。</summary>
    public bool IsScanButtonHighlighted => !_stateLoaded || !IsScanned || IsScanning || AllThreeProcessed;

    /// <summary>三类处理完成后，把视觉主按钮让给高亮的「重新扫描」；执行仍可点击但会二次确认。</summary>
    public bool IsExecuteButtonHighlighted => !AllThreeProcessed;

    public string ExecuteButtonHelpText => AllThreeProcessed
        ? "三类处理均已完成；再次执行会先弹出二次确认，防止误操作"
        : "按右侧摘要执行；执行前会自动重新扫描最新数据";

    // ---- 最新扫描后已完成的操作：复选框仅变灰提示，仍可再次勾选执行 ----
    public bool IsCleanDoneAfterScan => IsScanned && _stateLoaded && _cleanDoneAfterScan;
    public bool IsPromoteDoneAfterScan => IsScanned && _stateLoaded && _promoteDoneAfterScan;
    public bool IsDedupDoneAfterScan => IsScanned && _stateLoaded && _dedupDoneAfterScan;
    public double CleanOptionOpacity => IsCleanDoneAfterScan ? 0.45 : 1.0;
    public double PromoteOptionOpacity => IsPromoteDoneAfterScan ? 0.45 : 1.0;
    public double DedupOptionOpacity => IsDedupDoneAfterScan ? 0.45 : 1.0;

    public string CleanOptionHelpText => IsCleanDoneAfterScan
        ? "最新数据库索引显示，本次扫描后已成功完成清理缩略图；复选框变灰仅作提示，仍可再次选择执行"
        : "清理多余缩略图：仅图片可用；本次扫描后尚未完成";
    public string PromoteOptionHelpText => IsPromoteDoneAfterScan
        ? "最新数据库索引显示，本次扫描后已成功完成补回缺失原图；复选框变灰仅作提示，仍可再次选择执行"
        : "补回缺失原图：仅图片可用；本次扫描后尚未完成";
    public string DedupOptionHelpText => IsDedupDoneAfterScan
        ? "最新数据库索引显示，本次扫描后已成功完成合并重复文件；复选框变灰仅作提示，仍可再次选择执行"
        : "合并重复文件：所有文件类型可用；本次扫描后尚未完成";

    // ---- 文件类型复选框：最新扫描后该类型已有成功处理记录则变灰，仍可选择 ----
    public bool IsImageProcessedAfterScan => IsScanned && _stateLoaded && _imageProcessedAfterScan;
    public bool IsEmojiProcessedAfterScan => IsScanned && _stateLoaded && _emojiProcessedAfterScan;
    public bool IsVideoProcessedAfterScan => IsScanned && _stateLoaded && _videoProcessedAfterScan;
    public bool AnyTypeProcessedAfterScan => IsImageProcessedAfterScan || IsEmojiProcessedAfterScan || IsVideoProcessedAfterScan;
    public bool AllTypesProcessedAfterScan => IsImageProcessedAfterScan && IsEmojiProcessedAfterScan && IsVideoProcessedAfterScan;
    public double ImageTypeOpacity => IsImageProcessedAfterScan ? 0.45 : 1.0;
    public double EmojiTypeOpacity => IsEmojiProcessedAfterScan ? 0.45 : 1.0;
    public double VideoTypeOpacity => IsVideoProcessedAfterScan ? 0.45 : 1.0;
    public double AllTypesOptionOpacity => AllTypesProcessedAfterScan ? 0.45 : 1.0;
    public string ImageTypeHelpText => IsImageProcessedAfterScan
        ? "最新数据库索引显示，图片在本次扫描后已有成功处理记录；复选框变灰仅作提示，仍可选择"
        : "图片：本次扫描后尚未有成功处理记录";
    public string EmojiTypeHelpText => IsEmojiProcessedAfterScan
        ? "最新数据库索引显示，表情在本次扫描后已有成功处理记录；复选框变灰仅作提示，仍可选择"
        : "表情：本次扫描后尚未有成功处理记录";
    public string VideoTypeHelpText => IsVideoProcessedAfterScan
        ? "最新数据库索引显示，视频在本次扫描后已有成功处理记录；复选框变灰仅作提示，仍可选择"
        : "视频：本次扫描后尚未有成功处理记录";
    public string AllTypesHelpText => AllTypesProcessedAfterScan
        ? "图片、表情、视频在本次扫描后都已有成功处理记录；全部复选框也会变灰，但仍可点选"
        : "勾选三者后自动选中；也可用此项一次选中/取消图片、表情、视频";
    public string TypeProcessedHint => AnyTypeProcessedAfterScan
        ? "变灰的类型已在本次扫描后处理过，仍可选择；未变灰的尚未处理。"
        : "";

    public void Init() => RefreshAll();

    private void InvalidateScanStateAfterLocationChange()
    {
        _stateLoaded = false;
        _cleanDoneAfterScan = false;
        _promoteDoneAfterScan = false;
        _dedupDoneAfterScan = false;
        _imageProcessedAfterScan = false;
        _emojiProcessedAfterScan = false;
        _videoProcessedAfterScan = false;
        _hasOptimizationHistory = false;
        _lastOptimizationAt = null;
        _lastOptimizationAction = null;
        _lastScanShort = "";
        _lastScanError = "";
        _lastRunOutcome = RunOutcome.None;
        _isScanned = false;
        _picCountText = "读取中…";
        _videoCountText = "读取中…";
        _emojiCountText = "读取中…";
        _dataRootHint = "正在检查 QQ 数据文件夹…";
        _showDataRootWarning = false;
        Snapshot = new List<MonthScanResult>();
        ResultText = "";
        ClearSpaceReport();
        OnPropertyChanged(nameof(PicCountText));
        OnPropertyChanged(nameof(VideoCountText));
        OnPropertyChanged(nameof(EmojiCountText));
        OnPropertyChanged(nameof(DataRootHint));
        OnPropertyChanged(nameof(ShowDataRootWarning));
        OnPropertyChanged(nameof(ShowDataRootHint));
        OnPropertyChanged(nameof(IsScanned));
        ExportCommand.RaiseCanExecuteChanged();
        NotifyScanStateChanged();
    }

    private void NotifyScanStateChanged()
    {
        OnPropertyChanged(nameof(ScanButtonText));
        OnPropertyChanged(nameof(ScanStatusText));
        OnPropertyChanged(nameof(CanEditOptions));
        OnPropertyChanged(nameof(CanEditCleanPromote));
        OnPropertyChanged(nameof(CanStartSelectedPlan));
        OnPropertyChanged(nameof(CanExportCsv));
        OnPropertyChanged(nameof(ShowLockedHint));
        NotifyProcessingStateChanged();
    }

    private void ClearSpaceReport()
    {
        _hasSpaceReport = false;
        _spaceHeadlineAmount = "";
        _spaceHeadlineLabel = "";
        _spaceHeadlineDetail = "";
        _spaceBreakdown = "";
        _spaceNetText = "";
        OnPropertyChanged(nameof(HasSpaceReport));
        OnPropertyChanged(nameof(SpaceHeadlineAmount));
        OnPropertyChanged(nameof(SpaceHeadlineLabel));
        OnPropertyChanged(nameof(SpaceHeadlineDetail));
        OnPropertyChanged(nameof(SpaceBreakdown));
        OnPropertyChanged(nameof(SpaceNetText));
    }

    /// <summary>把一次工作流的结果换算为直观的空间占用汇报（已释放 / 回收站待释放 / 复制新增占用）。</summary>
    private void ApplySpaceReport(WorkflowResult r, bool cleanPermanent)
    {
        var details = new List<string>();
        long releasedNow = 0, recyclePending = 0, newUsage = 0;

        if (r.Clean is not null)
        {
            var bytes = r.Clean.DeletedBytes;
            if (cleanPermanent)
            {
                releasedNow += bytes;
                details.Add($"清理缩略图：永久删除 {r.Clean.Deleted:N0} 个 · 已释放 {UiFormat.Bytes(bytes)}");
            }
            else
            {
                recyclePending += bytes;
                details.Add($"清理缩略图：移入回收站 {r.Clean.Deleted:N0} 个 · {UiFormat.Bytes(bytes)}（清空回收站后可释放）");
            }
        }
        if (r.Promote is not null)
        {
            newUsage += r.Promote.CopiedBytes;
            details.Add(r.Promote.CopiedBytes > 0
                ? $"补回缺失原图：复制 {r.Promote.Promoted:N0} 张 · 新增占用 {UiFormat.Bytes(r.Promote.CopiedBytes)}"
                : $"补回缺失原图：成功 {r.Promote.Promoted:N0} 张 · 未新增占用");
        }

        var hasDedup = r.Dedup is not null && r.DedupReport is not null;
        if (hasDedup)
        {
            releasedNow += r.Dedup!.LinkedBytes;
            details.Add($"合并重复文件：新增硬链接 {r.Dedup.Linked:N0} 个 · 本次新释放 {UiFormat.Bytes(r.Dedup.LinkedBytes)}");
        }

        if (hasDedup)
        {
            _spaceHeadlineAmount = UiFormat.Bytes(r.DedupReport!.DupBytes);
            _spaceHeadlineLabel = r.Dedup!.Failed.Count == 0 ? "去重累计节省空间" : "去重可节省空间（有失败）";
            _spaceHeadlineDetail = $"{r.DedupReport.Groups:N0} 组重复内容只保留一份物理数据 · 本次新增释放 {UiFormat.Bytes(r.Dedup.LinkedBytes)}";
        }
        else if (releasedNow > 0)
        {
            _spaceHeadlineAmount = UiFormat.Bytes(releasedNow);
            _spaceHeadlineLabel = "本次实际释放空间";
            _spaceHeadlineDetail = "永久删除的缩略图已经立即释放磁盘空间。";
        }
        else if (recyclePending > 0)
        {
            _spaceHeadlineAmount = UiFormat.Bytes(recyclePending);
            _spaceHeadlineLabel = "已移入回收站 · 待释放";
            _spaceHeadlineDetail = "清空回收站后才会真正释放磁盘空间。";
        }
        else if (newUsage > 0)
        {
            _spaceHeadlineAmount = UiFormat.Bytes(newUsage);
            _spaceHeadlineLabel = "本次空间占用增加";
            _spaceHeadlineDetail = "补回原图采用复制模式，新增了原图文件。";
        }
        else
        {
            _spaceHeadlineAmount = "0 B";
            _spaceHeadlineLabel = "本次未减少空间";
            _spaceHeadlineDetail = "";
        }

        var net = releasedNow - newUsage;
        _spaceNetText = net >= 0
            ? $"本次实际净减少 {UiFormat.Bytes(net)}"
            : $"本次实际净增加 {UiFormat.Bytes(-net)}";
        if (recyclePending > 0)
            _spaceNetText += $"；回收站清空后可再释放 {UiFormat.Bytes(recyclePending)}";
        _spaceBreakdown = string.Join("\n", details);
        _hasSpaceReport = true;

        OnPropertyChanged(nameof(HasSpaceReport));
        OnPropertyChanged(nameof(SpaceHeadlineAmount));
        OnPropertyChanged(nameof(SpaceHeadlineLabel));
        OnPropertyChanged(nameof(SpaceHeadlineDetail));
        OnPropertyChanged(nameof(SpaceBreakdown));
        OnPropertyChanged(nameof(SpaceNetText));
    }

    private void NotifyProcessingStateChanged()
    {
        OnPropertyChanged(nameof(AllThreeProcessed));
        OnPropertyChanged(nameof(ProcessingProgressText));
        OnPropertyChanged(nameof(ScanButtonHelpText));
        OnPropertyChanged(nameof(ExecuteButtonHelpText));
        OnPropertyChanged(nameof(IsScanButtonHighlighted));
        OnPropertyChanged(nameof(IsExecuteButtonHighlighted));
        OnPropertyChanged(nameof(IsCleanDoneAfterScan));
        OnPropertyChanged(nameof(IsPromoteDoneAfterScan));
        OnPropertyChanged(nameof(IsDedupDoneAfterScan));
        OnPropertyChanged(nameof(CleanOptionOpacity));
        OnPropertyChanged(nameof(PromoteOptionOpacity));
        OnPropertyChanged(nameof(DedupOptionOpacity));
        OnPropertyChanged(nameof(CleanOptionHelpText));
        OnPropertyChanged(nameof(PromoteOptionHelpText));
        OnPropertyChanged(nameof(DedupOptionHelpText));
        OnPropertyChanged(nameof(IsImageProcessedAfterScan));
        OnPropertyChanged(nameof(IsEmojiProcessedAfterScan));
        OnPropertyChanged(nameof(IsVideoProcessedAfterScan));
        OnPropertyChanged(nameof(AnyTypeProcessedAfterScan));
        OnPropertyChanged(nameof(AllTypesProcessedAfterScan));
        OnPropertyChanged(nameof(ImageTypeOpacity));
        OnPropertyChanged(nameof(EmojiTypeOpacity));
        OnPropertyChanged(nameof(VideoTypeOpacity));
        OnPropertyChanged(nameof(AllTypesOptionOpacity));
        OnPropertyChanged(nameof(ImageTypeHelpText));
        OnPropertyChanged(nameof(EmojiTypeHelpText));
        OnPropertyChanged(nameof(VideoTypeHelpText));
        OnPropertyChanged(nameof(AllTypesHelpText));
        OnPropertyChanged(nameof(TypeProcessedHint));
        OnPropertyChanged(nameof(CanStartSelectedPlan));
        NotifyGuideChanged();
    }

    private void ApplyProcessingState(ProcessingState state)
    {
        _cleanDoneAfterScan = state.CleanDoneAfterScan;
        _promoteDoneAfterScan = state.PromoteDoneAfterScan;
        _dedupDoneAfterScan = state.DedupDoneAfterScan;
        _imageProcessedAfterScan = state.ImageProcessedAfterScan;
        _emojiProcessedAfterScan = state.EmojiProcessedAfterScan;
        _videoProcessedAfterScan = state.VideoProcessedAfterScan;
        _hasOptimizationHistory = state.HasHistory;
        _lastOptimizationAt = state.LastOptimizationAt;
        _lastOptimizationAction = state.LastAction;
        NotifyProcessingStateChanged();
    }

    private void RefreshAll() => _ = RefreshAllAsync();

    private async Task RefreshAllAsync()
    {
        var token = ++_refreshToken;
        var dbPath = AppState.Settings.ResolveDbPath();
        var dataRoot = AppState.Settings.ResolveDataRoot();
        var picRoot = AppState.Settings.ResolvePicRoot();
        var result = await Task.Run(() => BuildRefreshState(dbPath, dataRoot, picRoot));

        if (token != _refreshToken)
            return;

        DbInfoText = result.DbInfo;
        _stateLoaded = true;
        _lastScanShort = result.LastScanShort;
        PicCountText = result.PicCount;
        VideoCountText = result.VideoCount;
        EmojiCountText = result.EmojiCount;
        DataRootHint = result.DataRootHint;
        ShowDataRootWarning = result.DataRootWarning;
        ApplyProcessingState(result.Processing);
        IsScanned = result.IsScanned;
        // IsScanned 未变化时 setter 不触发，这里统一刷新衍生属性与引导。
        NotifyScanStateChanged();
        ExportCommand.RaiseCanExecuteChanged();
    }

    private sealed record RefreshState(string DbInfo, bool IsScanned, string LastScanShort,
        string PicCount, string VideoCount, string EmojiCount, string DataRootHint, bool DataRootWarning,
        ProcessingState Processing);

    private static RefreshState BuildRefreshState(string dbPath, string dataRoot, string picRoot)
    {
        var hint = "选择 QQ 的 nt_data 文件夹（里面应有 Pic、Video、Emoji）。";
        var warning = false;
        if (string.IsNullOrWhiteSpace(dataRoot))
        {
            hint = "尚未选择 QQ 数据文件夹。";
        }
        else if (!Directory.Exists(dataRoot))
        {
            hint = "找不到这个文件夹，请重新选择。";
            warning = true;
        }
        else
        {
            var present = new List<string>();
            if (Directory.Exists(Path.Combine(dataRoot, "Pic"))) present.Add("图片");
            if (Directory.Exists(Path.Combine(dataRoot, "Video"))) present.Add("视频");
            if (Directory.Exists(Path.Combine(dataRoot, "Emoji"))) present.Add("表情");
            if (present.Count == 0)
            {
                hint = "这里没有 Pic、Video 或 Emoji 文件夹，请选择 QQ 的 nt_data 目录。";
                warning = true;
            }
            else
            {
                hint = $"目录有效 · 找到：{string.Join("、", present)}";
            }
        }

        try
        {
            using var db = new HashCacheDb(dbPath);
            var sources = db.LoadDataSources();
            var (hash, ops) = db.GetStats();
            var len = File.Exists(dbPath) ? new FileInfo(dbPath).Length : 0;
            var dbInfo = $"哈希缓存 {hash:N0} 条 · 操作历史 {ops:N0} 条 · {UiFormat.Bytes(len)}";

            var picCount = "未扫描";
            var videoCount = "未扫描";
            var emojiCount = "未扫描";
            DateTime? latest = null;
            var validCount = 0;

            if (!string.IsNullOrWhiteSpace(picRoot) && sources.TryGetValue("pic", out var pic) && SamePath(pic.Root, picRoot))
            {
                picCount = $"{pic.Files:N0} 个文件";
                latest = pic.ScannedAt;
                validCount++;
            }
            if (!string.IsNullOrWhiteSpace(dataRoot) && sources.TryGetValue("video", out var video)
                && SamePath(video.Root, Path.Combine(dataRoot, "Video")))
            {
                videoCount = $"{video.Files:N0} 个文件";
                if (latest is null || video.ScannedAt > latest) latest = video.ScannedAt;
                validCount++;
            }
            if (!string.IsNullOrWhiteSpace(dataRoot) && sources.TryGetValue("emoji", out var emoji)
                && SamePath(emoji.Root, Path.Combine(dataRoot, "Emoji")))
            {
                emojiCount = $"{emoji.Files:N0} 个文件";
                if (latest is null || emoji.ScannedAt > latest) latest = emoji.ScannedAt;
                validCount++;
            }

            var lastShort = latest?.ToString("MM-dd HH:mm") ?? "";
            var processing = ProcessingStateService.Evaluate(db.LoadOps(500), latest);
            return new RefreshState(dbInfo, validCount > 0, lastShort,
                picCount, videoCount, emojiCount, hint, warning, processing);
        }
        catch (Exception ex)
        {
            AppLog.Warn("界面", "刷新工作台扫描状态失败", ex);
            return new RefreshState($"数据库暂不可用：{ex.Message}", false, "",
                "—", "—", "—", hint, warning, ProcessingState.Empty);
        }
    }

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

    /// <summary>右侧栏快捷扫描入口：如果已经有任务就只记录提示，不启动第二份扫描。</summary>
    public void RequestScan()
    {
        if (!CanStartTask)
        {
            EmitLog("提示：已有任务正在运行，请等待完成或先取消。");
            return;
        }
        if (ScanCommand.CanExecute(null))
            ScanCommand.Execute(null);
    }

    /// <summary>停止当前扫描或优化：先写日志再触发取消令牌；真正的收尾由后台任务在安全点退出。</summary>
    public void RequestStop()
    {
        if (!IsBusy)
            return;
        EmitLog("已请求停止当前任务，正在安全收尾…");
        AppLog.Info("操作", "用户点击停止当前任务");
        if (CancelCommand.CanExecute(null))
            CancelCommand.Execute(null);
    }

    /// <summary>把整段扫描/优化放到独立后台线程（LongRunning），不占用 UI 线程与线程池排队。</summary>
    private static Task<T> RunOnDedicatedThread<T>(Func<Task<T>> action)
        => Task.Factory.StartNew(() => action().GetAwaiter().GetResult(),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private async Task ScanAsync()
    {
        if (IsBusy)
            return;

        var dataRoot = AppState.Settings.ResolveDataRoot();
        var dbPath = AppState.Settings.ResolveDbPath();
        if (string.IsNullOrWhiteSpace(dataRoot) || !Directory.Exists(dataRoot))
        {
            _lastScanError = "请先选择有效的 QQ 数据文件夹（nt_data）";
            NotifyGuideChanged();
            EmitError("无法开始扫描：" + _lastScanError + "。");
            return;
        }

        if (!TryBeginRun(out var ct))
        {
            EmitLog("提示：已有任务正在运行，请等待完成或先取消。");
            return;
        }

        var watch = Stopwatch.StartNew();
        var progress = ProgressAdapter();
        _lastScanError = "";
        _lastRunOutcome = RunOutcome.None;
        _cleanDoneAfterScan = false;
        _promoteDoneAfterScan = false;
        _dedupDoneAfterScan = false;
        _imageProcessedAfterScan = false;
        _emojiProcessedAfterScan = false;
        _videoProcessedAfterScan = false;
        ResultText = "";
        ClearSpaceReport();
        IsScanning = true;
        NotifyProcessingStateChanged();
        try
        {
            EmitLog($"开始扫描全部数据：{dataRoot}");
            EmitProgress(new ProgressInfo("准备扫描", 0, 0, "正在查找数据目录…"));
            AppLog.Info("操作", $"用户开始扫描：数据根={dataRoot}，数据库={dbPath}");

            // 整个扫描（含枚举、统计、写 data_sources）留在后台线程，UI 不阻塞。
            // 独立后台线程承载整次扫描；进度通过控件合并回 UI，不占用 UI 线程。
            Snapshot = await RunOnDedicatedThread(async () =>
            {
                var snap = await ScanStateService.ScanAllSourcesAsync(dataRoot, dbPath, progress, ct);
                // 扫描也作为一条独立操作记录，供“最近操作”按时间与各处理类型分开展示。
                using var scanDb = new HashCacheDb(dbPath);
                scanDb.LogOps("扫描", "", OpsSummary.BuildScanDetail(scanDb.LoadDataSources()));
                return snap;
            });
            watch.Stop();
            _stateLoaded = true;
            _lastScanShort = DateTime.Now.ToString("MM-dd HH:mm");
            IsScanned = true;
            EmitProgress(new ProgressInfo("扫描完成", 1, 1,
                $"图片 {Snapshot.Count} 个月 · 用时 {watch.Elapsed.TotalSeconds:F1} 秒", ProgressState.Completed));
            EmitLog($"扫描完成：图片 {Snapshot.Count} 个月，用时 {watch.Elapsed.TotalSeconds:F2} 秒。日志已写入 {AppLog.CurrentLogFile}");
            AppState.NotifyStateChanged();
        }
        catch (OperationCanceledException)
        {
            watch.Stop();
            _lastScanError = "扫描已取消";
            EmitProgress(new ProgressInfo("扫描已取消", 0, 0, $"已停止，用时 {watch.Elapsed.TotalSeconds:F1} 秒", ProgressState.Cancelled));
            EmitLog($"扫描已取消（已进行 {watch.Elapsed.TotalSeconds:F2} 秒）。");
        }
        catch (Exception ex)
        {
            watch.Stop();
            _lastScanError = $"扫描失败：{ex.Message}";
            EmitProgress(new ProgressInfo("扫描失败", 0, 0, ex.Message, ProgressState.Failed));
            EmitError($"扫描失败：{ex.Message}（见日志 {AppLog.CurrentLogFile}）", ex);
        }
        finally
        {
            IsScanning = false;
            EndRun();
            ExportCommand.RaiseCanExecuteChanged();
            RefreshAll();
        }
    }

    private Task BrowseAsync()
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog();
        dialog.Description = "选择 QQ 数据目录（包含 Pic、Video、Emoji）";
        dialog.ShowNewFolderButton = false;
        if (!string.IsNullOrWhiteSpace(DataRoot) && Directory.Exists(DataRoot))
            dialog.SelectedPath = DataRoot;
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
            DataRoot = dialog.SelectedPath;
        return Task.CompletedTask;
    }

    private Task BrowseDbAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择数据库文件",
            Filter = "SQLite 数据库 (*.db)|*.db|所有文件 (*.*)|*.*",
            CheckFileExists = true,
        };
        if (!string.IsNullOrWhiteSpace(DbPath))
            dialog.FileName = DbPath;
        if (dialog.ShowDialog() == true)
            DbPath = dialog.FileName;
        return Task.CompletedTask;
    }

    private void OpenLogs()
    {
        try
        {
            var dir = AppLog.LogDirectory;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
            EmitLog($"已打开日志文件夹：{dir}");
        }
        catch (Exception ex)
        {
            EmitError($"无法打开日志文件夹：{ex.Message}", ex);
        }
    }

    private async Task ExportCsvAsync()
    {
        if (Snapshot.Count == 0)
            return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出扫描统计",
            Filter = "CSV 文件 (*.csv)|*.csv",
            DefaultExt = ".csv",
            FileName = $"扫描统计_{DateTime.Now:yyyyMMdd_HHmmss}.csv",
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog() != true)
            return;
        var file = dialog.FileName;
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("月份,Ori基名,Thumb总数,Safe数,Keep数,Safe大小,Keep大小");
        foreach (var r in Snapshot)
            sb.AppendLine($"{r.Month},{r.OriCount},{r.Safe.Count + r.Keep.Count},{r.Safe.Count},{r.Keep.Count},{r.SafeBytes},{r.KeepBytes}");
        var text = sb.ToString();
        await Task.Run(() => File.WriteAllText(file, text, System.Text.Encoding.UTF8));
        EmitLog($"已导出 {file}（{Snapshot.Count} 行）。");
    }

    // ======================= 动态操作引导 =======================

    public string GuideStepLabel
    {
        get
        {
            if (IsScanning) return "步骤 0 / 4 · 扫描数据";
            if (IsOptimizing) return "步骤 3 / 4 · 确认并执行";
            if (!string.IsNullOrEmpty(_lastScanError)) return "步骤 0 / 4 · 扫描数据";
            if (!_stateLoaded) return "正在准备…";
            if (!IsScanned) return "步骤 0 / 4 · 扫描数据";
            if (_lastRunOutcome is RunOutcome.Failed or RunOutcome.Cancelled) return "本次任务结果";
            if (AllThreeProcessed) return "三种处理均已完成 · 可重新扫描";
            if (_lastRunOutcome == RunOutcome.Success) return "本次任务结果";
            if (NoActionsSelected) return HasSelectedTypes ? "步骤 2 / 4 · 选择操作" : "步骤 1 / 4 · 选择文件类型";
            return "步骤 3 / 4 · 确认并执行";
        }
    }

    public string GuideTitle
    {
        get
        {
            if (IsScanning) return "正在扫描数据…";
            if (IsOptimizing) return "正在执行优化…";
            if (_lastScanError == "扫描已取消") return "扫描已取消";
            if (!string.IsNullOrEmpty(_lastScanError)) return "扫描还没有完成";
            if (!_stateLoaded) return "正在读取扫描记录…";
            if (!IsScanned) return "第 0 步：先扫描数据";
            if (_lastRunOutcome == RunOutcome.Failed) return "本次执行有未完成项";
            if (_lastRunOutcome == RunOutcome.Cancelled) return "本次执行已取消";
            if (AllThreeProcessed) return "三种处理均已完成，建议重新扫描";
            if (_lastRunOutcome == RunOutcome.Success) return "本次优化已完成";
            if (NoActionsSelected) return HasSelectedTypes ? "扫描完成，请选择至少一项操作" : "扫描完成，请选择文件类型";
            return "可以开始了：确认后执行";
        }
    }

    public string GuideText
    {
        get
        {
            if (IsScanning)
                return "只读取文件信息，不改动任何 QQ 文件；右侧进度会实时更新，可随时取消。";
            if (IsOptimizing)
                return "请关注右侧运行进度；每个阶段会按顺序完成，必要时可点击取消。";
            if (_lastScanError == "扫描已取消")
                return "已停止本次扫描，未写入本次不完整结果。点击「重新扫描」可重新开始；直接执行优化前也会自动扫描。";
            if (!string.IsNullOrEmpty(_lastScanError))
                return _lastScanError + "。请检查数据文件夹、数据库位置或日志后重试。";
            if (!_stateLoaded)
                return "马上就好。随后会告诉你下一步该做什么。";
            if (!IsScanned)
                return "已选择 QQ 数据文件夹？点下方「扫描全部」只读统计。扫描完成后，下面的对象和操作会自动解锁。";
            if (_lastRunOutcome == RunOutcome.Failed)
                return "请查看右侧结果和运行日志，根据日志处理后再重试；已成功完成的阶段结果会保留。";
            if (_lastRunOutcome == RunOutcome.Cancelled)
                return "任务已停止，不会继续执行未完成的阶段；可以调整选项后重新开始。";
            if (AllThreeProcessed)
                return "当前扫描后的清理、补回原图和合并重复文件三类处理均已完成。点击高亮的「重新扫描」刷新数据源统计；如仍需再次执行，会先弹出二次确认。";
            if (_lastRunOutcome == RunOutcome.Success)
                return "右侧显示结果摘要。若要继续，可以调整选项再次执行，或重新扫描查看最新数量。";
            if (NoActionsSelected)
            {
                if (!HasSelectedTypes)
                    return "请先在第 1 步勾选至少一种文件类型（图片、表情或视频）；三者都选会自动勾选「全部」。";
                if (!ProcessImages)
                    return "当前选择的文件类型只支持「合并重复文件」：请在「要做什么」里勾选它，再执行。";
                return "在「要做什么」里勾选清理、补回原图或合并重复文件；不确定时，只勾选无损的「合并重复文件」。";
            }
            if (!ProcessImages)
                return $"当前只处理{SelectedScopeName}，仅支持合并重复文件；确认右侧摘要后点击「开始执行」，执行前会再次自动扫描。";
            return $"将处理{SelectedScopeName}。确认右侧摘要后点击「开始执行」，执行前会再次自动扫描。";
        }
    }

    private void NotifyGuideChanged()
    {
        OnPropertyChanged(nameof(GuideStepLabel));
        OnPropertyChanged(nameof(GuideTitle));
        OnPropertyChanged(nameof(GuideText));
    }

    // ======================= 第 1/2 步：对象与操作 =======================

    // 可多选的三种文件类型；三者全选时 ProcessAll 自动为 true，勾选/取消「全部」会联动三者。
    public bool ProcessImages
    {
        get => _processImages;
        set
        {
            if (SetProperty(ref _processImages, value))
                OnTypeSelectionChanged();
        }
    }

    public bool ProcessEmoji
    {
        get => _processEmoji;
        set
        {
            if (SetProperty(ref _processEmoji, value))
                OnTypeSelectionChanged();
        }
    }

    public bool ProcessVideo
    {
        get => _processVideo;
        set
        {
            if (SetProperty(ref _processVideo, value))
                OnTypeSelectionChanged();
        }
    }

    /// <summary>由三者共同决定；直接勾选会选中三者，取消会取消三者。</summary>
    public bool ProcessAll
    {
        get => _processImages && _processEmoji && _processVideo;
        set
        {
            if (ProcessAll == value)
                return;
            SetProcessTypes(value);
        }
    }

    private void SetProcessTypes(bool value)
    {
        var changed = false;
        if (_processImages != value) { _processImages = value; OnPropertyChanged(nameof(ProcessImages)); changed = true; }
        if (_processEmoji != value) { _processEmoji = value; OnPropertyChanged(nameof(ProcessEmoji)); changed = true; }
        if (_processVideo != value) { _processVideo = value; OnPropertyChanged(nameof(ProcessVideo)); changed = true; }
        if (changed)
            OnTypeSelectionChanged();
    }

    private void OnTypeSelectionChanged()
    {
        if (!_processImages)
        {
            // 清理与补回只适用于图片；取消图片后自动取消，避免“勾选了却被跳过”。
            if (_doClean) { _doClean = false; OnPropertyChanged(nameof(DoClean)); }
            if (_doPromote) { _doPromote = false; OnPropertyChanged(nameof(DoPromote)); }
        }
        OnPropertyChanged(nameof(ProcessAll));
        OnPropertyChanged(nameof(HasSelectedTypes));
        OnPropertyChanged(nameof(NoTypesSelected));
        OnPropertyChanged(nameof(CanUseCleanPromote));
        OnPropertyChanged(nameof(CanEditCleanPromote));
        OnPropertyChanged(nameof(ScopeDescription));
        OnPropertyChanged(nameof(CleanSettingsVisible));
        OnPropertyChanged(nameof(PromoteSettingsVisible));
        NotifyPlanChanged();
    }

    public bool HasSelectedTypes => _processImages || _processEmoji || _processVideo;
    public bool NoTypesSelected => !HasSelectedTypes;

    /// <summary>清理/补回仅适用于图片数据源（只要图片被选中即可用）。</summary>
    public bool CanUseCleanPromote => _processImages;

    public string ScopeDescription
    {
        get
        {
            var labels = SelectedTypeLabels();
            if (labels.Count == 0)
                return "请至少选择一种要处理的文件类型。";
            if (labels.Count == 1)
            {
                if (_processImages) return "只处理图片：可清理缩略图、补回缺失原图、合并重复文件。";
                if (_processEmoji) return "只处理表情：仅支持合并重复文件，不会删除表情。";
                return "只处理视频：仅支持合并重复文件，不会删除视频。";
            }
            if (labels.Count == 3)
                return "处理图片、表情、视频：清理和补回只针对图片，合并重复文件覆盖全部。";
            var joined = string.Join("、", labels);
            return _processImages
                ? $"处理{joined}：清理和补回只针对图片，合并重复文件覆盖所选类型。"
                : $"处理{joined}：仅支持合并重复文件，不会删除这些文件。";
        }
    }

    private List<string> SelectedTypeLabels()
    {
        var labels = new List<string>();
        if (_processImages) labels.Add("图片");
        if (_processEmoji) labels.Add("表情");
        if (_processVideo) labels.Add("视频");
        return labels;
    }

    private string SelectedScopeName
    {
        get
        {
            var labels = SelectedTypeLabels();
            return labels.Count == 3 ? "全部数据" : labels.Count == 0 ? "未选择类型" : string.Join("、", labels);
        }
    }

    public bool DoClean
    {
        get => _doClean;
        set
        {
            if (SetProperty(ref _doClean, value))
            {
                OnPropertyChanged(nameof(CleanSettingsVisible));
                NotifyPlanChanged();
            }
        }
    }

    public bool DoPromote
    {
        get => _doPromote;
        set
        {
            if (SetProperty(ref _doPromote, value))
            {
                OnPropertyChanged(nameof(PromoteSettingsVisible));
                NotifyPlanChanged();
            }
        }
    }

    public bool DoDedup
    {
        get => _doDedup;
        set
        {
            if (SetProperty(ref _doDedup, value))
            {
                OnPropertyChanged(nameof(DedupSettingsVisible));
                NotifyPlanChanged();
            }
        }
    }

    public bool CleanSettingsVisible => DoClean && CanUseCleanPromote;
    public bool PromoteSettingsVisible => DoPromote && CanUseCleanPromote;
    public bool DedupSettingsVisible => DoDedup;

    public string Months
    {
        get => _months;
        set
        {
            if (SetProperty(ref _months, value))
                NotifyPlanChanged();
        }
    }

    /// <summary>0=回收站，1=永久删除。</summary>
    public int CleanMode
    {
        get => _cleanMode;
        set
        {
            if (SetProperty(ref _cleanMode, value))
                NotifyPlanChanged();
        }
    }

    /// <summary>默认不移动（复制到 Ori，源 Thumb 保留）。</summary>
    public bool PromoteMove
    {
        get => _promoteMove;
        set
        {
            if (SetProperty(ref _promoteMove, value))
                NotifyPlanChanged();
        }
    }

    public bool RebuildCache
    {
        get => _rebuildCache;
        set
        {
            if (SetProperty(ref _rebuildCache, value))
                NotifyPlanChanged();
        }
    }

    public string ResultText
    {
        get => _resultText;
        private set
        {
            if (SetProperty(ref _resultText, value))
                OnPropertyChanged(nameof(HasResult));
        }
    }

    public bool HasResult => !string.IsNullOrWhiteSpace(ResultText);
    public bool HasSpaceReport => _hasSpaceReport;
    public string SpaceHeadlineAmount => _spaceHeadlineAmount;
    public string SpaceHeadlineLabel => _spaceHeadlineLabel;
    public string SpaceHeadlineDetail => _spaceHeadlineDetail;
    public string SpaceBreakdown => _spaceBreakdown;
    public string SpaceNetText => _spaceNetText;
    public string ExecuteButtonText => IsOptimizing ? "正在执行…" : "开始执行";
    public bool NoActionsSelected => !HasSelectedTypes || !(DoDedup || (ProcessImages && (DoClean || DoPromote)));
    public bool CanStartSelectedPlan => CanStartTask && _stateLoaded && IsScanned && HasSelectedTypes && !NoActionsSelected && !_isAwaitingConfirmation;

    /// <summary>用一句人话说明这次点击会发生什么，替代让用户自己猜勾选组合。</summary>
    public string PlanSummary
    {
        get
        {
            if (!HasSelectedTypes)
                return "请至少选择一种文件类型。";
            var scopeName = SelectedScopeName;
            var parts = new List<string>();
            if (ProcessImages && DoClean)
                parts.Add(CleanMode == 1 ? "永久删除图片的多余缩略图" : "把图片的多余缩略图移到回收站");
            if (ProcessImages && DoPromote)
                parts.Add(PromoteMove ? "把图片最清晰的缩略图移为缺失原图" : "把图片最清晰的缩略图复制为原图（保留缩略图）");
            if (DoDedup)
                parts.Add(RebuildCache ? $"重建哈希缓存并合并{scopeName}的重复文件（硬链接）" : $"合并{scopeName}的重复文件（硬链接，不删除内容）");
            if (parts.Count == 0)
                return "请至少勾选一项操作。";

            var monthFilter = string.Empty;
            if (ProcessImages && (DoClean || DoPromote) && !string.IsNullOrWhiteSpace(Months))
                monthFilter = $"，图片操作仅限月份 {Months.Trim()}";
            return $"将处理{scopeName}：{string.Join(" → ", parts)}{monthFilter}。";
        }
    }

    public string SafetyNote
    {
        get
        {
            if (!HasSelectedTypes)
                return "请先在第 1 步选择至少一种文件类型。";
            if (NoActionsSelected)
                return "请先在上方勾选至少一项操作。";
            if (DoClean && ProcessImages && CleanMode == 1)
                return "包含永久删除：缩略图删除后无法恢复，请先确认对象与月份。";
            if ((DoClean && CanUseCleanPromote) || (DoPromote && CanUseCleanPromote))
                return "包含改动文件的操作：清理默认进回收站，补回默认保留源缩略图。";
            return "仅合并重复文件：不删除原图或缩略图，文件名与预览不变。";
        }
    }

    private void NotifyPlanChanged()
    {
        // 用户改动计划后，上一轮“已完成/已取消”的引导不再适用。
        _lastRunOutcome = RunOutcome.None;
        OnPropertyChanged(nameof(PlanSummary));
        OnPropertyChanged(nameof(SafetyNote));
        OnPropertyChanged(nameof(NoActionsSelected));
        OnPropertyChanged(nameof(NoTypesSelected));
        OnPropertyChanged(nameof(HasSelectedTypes));
        OnPropertyChanged(nameof(CanStartSelectedPlan));
        NotifyGuideChanged();
    }

    private string ScopeTokens()
    {
        if (ProcessAll) return "all";
        var tokens = new List<string>();
        if (ProcessImages) tokens.Add("ori");
        if (ProcessEmoji) tokens.Add("emoji");
        if (ProcessVideo) tokens.Add("video");
        return tokens.Count == 0 ? "ori" : string.Join(",", tokens);
    }

    // ======================= 第 3 步：确认并执行 =======================

    private async Task ExecuteAsync()
    {
        if (IsBusy)
            return;

        var picRoot = AppState.Settings.ResolvePicRoot();
        if (string.IsNullOrWhiteSpace(picRoot) || !Directory.Exists(picRoot))
        {
            EmitError("无法开始：尚未设置有效的 QQ 数据文件夹，请先在第 0 步选择并扫描。");
            return;
        }
        if (!_stateLoaded || !IsScanned)
        {
            EmitError("请先完成第 0 步的扫描，再执行优化。");
            return;
        }
        if (!HasSelectedTypes)
        {
            EmitError("请先在第 1 步勾选至少一种要处理的文件类型。");
            return;
        }
        if (!DoDedup && !(ProcessImages && (DoClean || DoPromote)))
        {
            EmitError("请至少勾选一项要执行的操作。");
            return;
        }

        var scopeName = SelectedScopeName;
        var doClean = DoClean && ProcessImages;
        var doPromote = DoPromote && ProcessImages;
        if (!doClean && !doPromote && !DoDedup)
        {
            EmitError("当前处理对象下没有可执行的操作。");
            return;
        }

        // 已有优化历史时，先让用户确认是否真的要再次处理；取消不会启动任务或改动文件。
        if (!await ConfirmReoptimizationIfNeededAsync())
            return;

        if (!TryBeginRun(out var ct))
        {
            EmitLog("提示：已有任务正在运行，请等待完成或先取消。");
            return;
        }

        var watch = Stopwatch.StartNew();
        var progress = ProgressAdapter();
        ResultText = "";
        ClearSpaceReport();
        _lastRunOutcome = RunOutcome.None;
        _lastScanError = "";
        IsOptimizing = true;
        NotifyGuideChanged();
        try
        {
            EmitLog($"开始执行：{PlanSummary}");
            EmitProgress(new ProgressInfo("准备执行", 0, 0, "正在准备优化任务…"));
            AppLog.Info("操作", $"用户开始优化：范围={scopeName}，清理={doClean}，补回原图={doPromote}，去重={DoDedup}，去重重建缓存={RebuildCache}");

            var minSize = AppState.Settings.DedupMinSize;
            var threads = Math.Min(Math.Max(Environment.ProcessorCount, 1), 8);
            // 独立后台线程承载整次优化；所有阶段共享取消令牌，停止按钮可随时请求取消。
            var r = await RunOnDedicatedThread(() => WorkflowService.ExecuteAsync(picRoot,
                AppState.Settings.ResolveDbPath(),
                doClean, doPromote, DoDedup,
                new CleanOptions(CleanMode == 1, Months, AppState.Settings.BatchSize),
                new PromoteOptions(AppState.Settings.PromoteOrder, PromoteMove, Months),
                new DedupOptions(ScopeTokens(), minSize, threads, RebuildCache),
                progress, ct));

            watch.Stop();
            var lines = new List<string>();
            if (r.Clean is not null)
                lines.Add($"清理缩略图：删除 {r.Clean.Deleted:N0} / 缺失 {r.Clean.Missing:N0} / 失败 {r.Clean.Failed.Count:N0}");
            if (r.Promote is not null)
                lines.Add($"补回缺失原图：成功 {r.Promote.Promoted:N0} / 跳过 {r.Promote.Skipped:N0} / 失败 {r.Promote.Failed.Count:N0}");
            if (r.Dedup is not null && r.DedupReport is not null)
                lines.Add($"合并重复文件：{r.DedupReport.Groups:N0} 组 / 新链接 {r.Dedup.Linked:N0} / 已链接 {r.Dedup.AlreadyLinked:N0} / 可释放 {UiFormat.Bytes(r.DedupReport.DupBytes)}");
            var failures = r.Failures ?? new List<string>();
            if (failures.Count > 0)
                lines.Add("未完成：" + string.Join("；", failures));
            ResultText = string.Join("\n", lines);
            ApplySpaceReport(r, CleanMode == 1);
            EmitLog(ResultText.Replace("\n", "；"));
            EmitLog($"空间汇报：{SpaceHeadlineAmount} {SpaceHeadlineLabel}；{SpaceNetText}");

            if (failures.Count > 0)
            {
                _lastRunOutcome = RunOutcome.Failed;
                EmitProgress(new ProgressInfo("执行结束，但有操作未完成", 0, 0,
                    $"用时 {watch.Elapsed.TotalSeconds:F1} 秒，详见运行日志", ProgressState.Failed));
                EmitLog($"执行结束，但有 {failures.Count} 个阶段未完成，用时 {watch.Elapsed.TotalSeconds:F2} 秒。日志：{AppLog.CurrentLogFile}");
            }
            else
            {
                _lastRunOutcome = RunOutcome.Success;
                EmitProgress(new ProgressInfo("执行完成", 1, 1,
                    $"用时 {watch.Elapsed.TotalSeconds:F1} 秒", ProgressState.Completed));
                EmitLog($"执行完成，用时 {watch.Elapsed.TotalSeconds:F2} 秒。日志：{AppLog.CurrentLogFile}");
            }
            AppState.NotifyStateChanged();
        }
        catch (OperationCanceledException)
        {
            watch.Stop();
            _lastRunOutcome = RunOutcome.Cancelled;
            EmitProgress(new ProgressInfo("执行已取消", 0, 0, $"已停止，用时 {watch.Elapsed.TotalSeconds:F1} 秒", ProgressState.Cancelled));
            EmitLog($"执行已取消（已进行 {watch.Elapsed.TotalSeconds:F2} 秒）。");
        }
        catch (Exception ex)
        {
            watch.Stop();
            _lastRunOutcome = RunOutcome.Failed;
            EmitProgress(new ProgressInfo("执行失败", 0, 0, ex.Message, ProgressState.Failed));
            EmitError($"执行失败：{ex.Message}（见日志 {AppLog.CurrentLogFile}）", ex);
        }
        finally
        {
            IsOptimizing = false;
            EndRun();
            NotifyGuideChanged();
            RefreshAll();
        }
    }

    // ======================= 二次处理确认 =======================

    private async Task<bool> ConfirmReoptimizationIfNeededAsync()
    {
        _isAwaitingConfirmation = true;
        OnPropertyChanged(nameof(CanStartSelectedPlan));
        try
        {
            ProcessingState state;
            try
            {
                var dbPath = AppState.Settings.ResolveDbPath();
                var dataRoot = AppState.Settings.ResolveDataRoot();
                var picRoot = AppState.Settings.ResolvePicRoot();
                state = await Task.Run(() => ProcessingStateService.Load(dbPath, dataRoot, picRoot));
            }
            catch (Exception ex)
            {
                AppLog.Warn("操作", "读取优化历史失败，将按已知历史决定是否确认", ex);
                state = new ProcessingState(_hasOptimizationHistory || _lastRunOutcome != RunOutcome.None,
                    null, _lastOptimizationAt, _lastOptimizationAction,
                    _cleanDoneAfterScan, _promoteDoneAfterScan, _dedupDoneAfterScan,
                    _imageProcessedAfterScan, _emojiProcessedAfterScan, _videoProcessedAfterScan);
                if (!state.HasHistory)
                    return true;
            }

            ApplyProcessingState(state);
            if (!state.HasHistory)
                return true;
            if (ConfirmationRequested is null)
                return false; // 界面没有挂确认弹窗时，安全优先：不自动重复处理

            var message = BuildReoptimizationMessage(state);
            var confirmed = await ConfirmationRequested("检测到已经优化过，仍要继续吗？", message);
            if (!confirmed)
            {
                EmitLog("已取消本次执行：检测到之前做过优化，未进行二次处理。");
                AppLog.Info("操作", "用户取消二次处理确认");
                return false;
            }

            EmitLog("已确认继续执行：会先重新扫描最新数据，再按当前计划处理。");
            AppLog.Info("操作", "用户确认对已有优化记录的数据再次执行");
            return true;
        }
        finally
        {
            _isAwaitingConfirmation = false;
            OnPropertyChanged(nameof(CanStartSelectedPlan));
        }
    }

    private string BuildReoptimizationMessage(ProcessingState state)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("检测到当前数据库之前执行过优化");
        if (state.LastOptimizationAt is DateTime last)
            sb.Append($"（最近一次：{last:yyyy-MM-dd HH:mm}{(string.IsNullOrWhiteSpace(state.LastAction) ? "" : " · " + state.LastAction)}）");
        sb.Append("。\n\n");

        if (state.LatestScanAt is DateTime scan)
        {
            if (state.AllThreeDone)
                sb.Append($"最近一次扫描（{scan:yyyy-MM-dd HH:mm}）之后，三类处理均已完成：{state.CompletedLabels}。\n\n");
            else if (state.CompletedAfterScanCount > 0)
                sb.Append($"最近一次扫描（{scan:yyyy-MM-dd HH:mm}）之后只完成了：{state.CompletedLabels}；尚未完成：{state.PendingLabels}。上次优化可能未完成，或之后数据又有了新增。\n\n");
            else
                sb.Append($"最近一次扫描（{scan:yyyy-MM-dd HH:mm}）之后还没有处理记录，上次优化可能未完成、被取消，或之后的扫描尚未处理。\n\n");
        }
        else
        {
            sb.Append("当前数据库没有可用的扫描快照，之前那次优化可能未完成。\n\n");
        }

        sb.Append("继续后会先重新扫描最新数据，再执行：").Append(PlanSummary).Append("\n\n");
        sb.Append(state.AllThreeDone
            ? "如果只是误点了「开始执行」，建议取消并点击高亮的「重新扫描」。"
            : "请确认这是你想要的处理，避免重复或误操作。");
        return sb.ToString();
    }
}
