# 数据库为中心 UI 重构实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 把六页分裂 UI 重构为"数据库为中心"的三栏布局：首页（数据源+DB+扫描）+ 工作台（一键执行 清理/提升/去重 选项）+ 常驻右侧信息栏，窗口 960×600。

**Architecture:** 服务层新增 WorkflowService（编排扫描→清理→提升→去重）与 ScanStateService（快照/data_sources），全部纯 .NET 可控制台验证；UI 层 MainWindow 改三栏 Grid（左导航/中央 Frame/右栏），页面收敛为首页/工作台/设置三页，删除旧四页。

**Tech Stack:** .NET 9 / WinUI3 (WindowsAppSDK 1.7) / Microsoft.Data.Sqlite 9.0

## Global Constraints

- 构建必须用 VS MSBuild：`& "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe" ".\QQDataOptimizer.csproj" /p:Platform=x64 /m /v:m`（dotnet CLI 走 XamlCompiler.exe 静默失败）
- 服务层（Services\）不引用 WinUI；中文注释与 UI 文案；XAML 绑定用 x:Bind（DataTemplate 必须 x:DataType）
- 服务层已验证逻辑（PicScanner/CleanService/PromoteService/DedupService/HashCacheDb 既有 API）**不得改动签名与行为**，只允许在 HashCacheDb 增加新表与新方法
- 测试：svc-test 控制台工程 `%TEMP%\svc-test\`（Compile Include 链接 Services\*.cs）
- 项目不是 git 仓库：不做 commit 步骤
- 真实 QQ 数据 `<QQ数据根目录>\nt_data\Pic` 只读；写操作只在测试目录/临时目录验证

---

### Task 1: Settings 增加 DataRoot（数据根目录）与解析逻辑

**Files:**
- Modify: `Services\Settings.cs`

**Interfaces:**
- Consumes: 现有 `Settings` 类（JsonSerializer 持久化）
- Produces: `Settings.DataRoot`（string）、`Settings.ResolveDataRoot()`、`Settings.ResolvePicRoot()`——供首页/工作台/右栏使用

- [ ] **Step 1: 修改 Settings.cs**

```csharp
public string DataRoot { get; set; } = "";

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
```

- [ ] **Step 2: 验证编译**

Run: 上述 VS MSBuild 命令
Expected: 构建成功

---

### Task 2: HashCacheDb 增加 data_sources 表与方法

**Files:**
- Modify: `Services\HashCacheDb.cs`

**Interfaces:**
- Consumes: 现有 HashCacheDb（构造/LogOps）
- Produces: `record DataSourceRow(string Scope, string Root, DateTime ScannedAt, long Files, long Size)`、`UpsertDataSource(scope, root, files, size)`、`LoadDataSources()`、`(int HashCount, int OpsCount) GetStats()`

- [ ] **Step 1: 构造中创建表**（在现有 ops_log 创建之后追加）

```csharp
using (var ds = _conn.CreateCommand())
{
    ds.CommandText = """
        CREATE TABLE IF NOT EXISTS data_sources (
            scope TEXT PRIMARY KEY,
            root TEXT,
            scanned_at REAL,
            files INTEGER,
            size INTEGER
        );
        """;
    ds.ExecuteNonQuery();
}
```

- [ ] **Step 2: 新增方法**

```csharp
public record DataSourceRow(string Scope, string Root, DateTime ScannedAt, long Files, long Size);

public void UpsertDataSource(string scope, string root, long files, long size)
{
    using var cmd = _conn.CreateCommand();
    cmd.CommandText = """
        INSERT INTO data_sources (scope, root, scanned_at, files, size)
        VALUES ($s, $r, $t, $f, $z)
        ON CONFLICT(scope) DO UPDATE SET
            root=$r, scanned_at=$t, files=$f, size=$z
        """;
    cmd.Parameters.AddWithValue("$s", scope);
    cmd.Parameters.AddWithValue("$r", root);
    cmd.Parameters.AddWithValue("$t", DateTime.UtcNow.Subtract(DateTime.UnixEpoch).TotalSeconds);
    cmd.Parameters.AddWithValue("$f", files);
    cmd.Parameters.AddWithValue("$z", size);
    cmd.ExecuteNonQuery();
}

public Dictionary<string, DataSourceRow> LoadDataSources()
{
    var result = new Dictionary<string, DataSourceRow>(StringComparer.OrdinalIgnoreCase);
    using var cmd = _conn.CreateCommand();
    cmd.CommandText = "SELECT scope, root, scanned_at, files, size FROM data_sources";
    using var reader = cmd.ExecuteReader();
    while (reader.Read())
    {
        result[reader.GetString(0)] = new DataSourceRow(
            reader.GetString(0), reader.GetString(1),
            DateTime.UnixEpoch.AddSeconds(reader.GetDouble(2)).ToLocalTime(),
            reader.GetInt64(3), reader.GetInt64(4));
    }
    return result;
}

public (int HashCount, int OpsCount) GetStats()
{
    var hash = 0; var ops = 0;
    using (var cmd = _conn.CreateCommand())
    {
        cmd.CommandText = "SELECT COUNT(*) FROM hash_cache";
        hash = Convert.ToInt32(cmd.ExecuteScalar());
    }
    using (var cmd = _conn.CreateCommand())
    {
        cmd.CommandText = "SELECT COUNT(*) FROM ops_log";
        ops = Convert.ToInt32(cmd.ExecuteScalar());
    }
    return (hash, ops);
}
```

- [ ] **Step 3: 构建验证**

Run: VS MSBuild
Expected: 成功

---

### Task 3: ScanStateService（扫描快照 + data_sources 更新）

**Files:**
- Create: `Services\ScanStateService.cs`

**Interfaces:**
- Consumes: PicScanner（ListMonths/ScanMonth）、HashCacheDb（UpsertDataSource）、Settings.ResolvePicRoot
- Produces: `static List<MonthScanResult> ScanAll(string picRoot, IEnumerable<string>? only, IProgress<ProgressInfo>? progress, CancellationToken ct)`（更新 data_sources 的 pic 行并返回快照）、`static (long Files, long Size) Summarize(IReadOnlyList<MonthScanResult>)`

- [ ] **Step 1: 实现**

```csharp
namespace QQDataOptimizer.Services;

/// <summary>扫描快照：全量枚举+分类（不含哈希），结果落 data_sources 统计行。</summary>
public static class ScanStateService
{
    /// <summary>扫描全部（或指定）月份，更新 data_sources，返回内存快照。</summary>
    public static async Task<List<MonthScanResult>> ScanAllAsync(
        string picRoot, IEnumerable<string>? only,
        string dbPath,
        IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        var months = await Task.Run(() => PicScanner.ListMonths(picRoot, only), ct);
        var results = new List<MonthScanResult>();
        long files = 0, size = 0;
        var done = 0;
        foreach (var month in months)
        {
            ct.ThrowIfCancellationRequested();
            var r = await Task.Run(() => PicScanner.ScanMonth(picRoot, month), ct);
            results.Add(r);
            files += r.OriCount + r.Safe.Count + r.Keep.Count;
            size += r.SafeBytes + r.KeepBytes;
            done++;
            progress?.Report(new ProgressInfo("扫描", done, months.Count, month));
        }
        using var db = new HashCacheDb(dbPath);
        db.UpsertDataSource("pic", picRoot, files, size);
        return results;
    }
}
```

- [ ] **Step 2: 构建验证**

Run: VS MSBuild
Expected: 成功

---

### Task 4: WorkflowService（一键编排 清理→提升→去重）+ svc-test 验证

**Files:**
- Create: `Services\WorkflowService.cs`
- Modify: `%TEMP%\svc-test\Program.cs`（追加验证段）

**Interfaces:**
- Consumes: ScanStateService、CleanService、PromoteService、DedupService、HashCacheDb、PicScanner
- Produces:
  `record CleanOptions(bool Permanent, string Months, int BatchSize)`
  `record PromoteOptions(string Order, bool UseMove, string Months)`
  `record DedupOptions(string Scope, long MinSize, int Threads, bool Rebuild)`
  `record WorkflowResult(CleanResult? Clean, PromoteResult? Promote, DedupResult? Dedup, DedupReport? DedupReport, List<MonthScanResult> Snapshot)`
  `static Task<WorkflowResult> ExecuteAsync(string picRoot, string dbPath, bool doClean, bool doPromote, bool doDedup, CleanOptions? clean, PromoteOptions? promote, DedupOptions? dedup, IProgress<ProgressInfo>? progress, CancellationToken ct)`
- 行为：阶段进度 `scan`→`clean`→`promote`→`dedup`（仅选中项）；单阶段失败不阻断后续；每完成阶段写 LogOps；操作对象不相交故顺序固定安全

- [ ] **Step 1: 实现 WorkflowService.cs**

```csharp
namespace QQDataOptimizer.Services;

public record CleanOptions(bool Permanent, string Months, int BatchSize);
public record PromoteOptions(string Order, bool UseMove, string Months);
public record DedupOptions(string Scope, long MinSize, int Threads, bool Rebuild);

public record WorkflowResult(
    CleanResult? Clean, PromoteResult? Promote,
    DedupResult? Dedup, DedupReport? DedupReport,
    List<MonthScanResult> Snapshot);

/// <summary>一键优化编排：扫描 → 清理 → 提升 → 去重（选中项按序执行，互不阻断）。</summary>
public static class WorkflowService
{
    public static async Task<WorkflowResult> ExecuteAsync(
        string picRoot, string dbPath,
        bool doClean, bool doPromote, bool doDedup,
        CleanOptions? clean, PromoteOptions? promote, DedupOptions? dedup,
        IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        if (!doClean && !doPromote && !doDedup)
            throw new ArgumentException("至少选择一个操作");
        if (string.IsNullOrWhiteSpace(picRoot) || !Directory.Exists(picRoot))
            throw new ArgumentException($"Pic 根目录不存在：{picRoot}");

        // 1. 扫描快照（操作前总是自动刷新，保证最新）
        var snapshot = await ScanStateService.ScanAllAsync(
            picRoot, UiMonths(clean?.Months, promote?.Months), dbPath, progress, ct);

        CleanResult? cleanRet = null;
        PromoteResult? promoteRet = null;
        DedupResult? dedupRet = null;
        DedupReport? dedupReport = null;

        // 2. 清理
        if (doClean && clean is not null)
        {
            try
            {
                var safe = snapshot.SelectMany(r => r.Safe).ToList();
                progress?.Report(new ProgressInfo("clean", 0, safe.Count));
                cleanRet = clean.Permanent
                    ? await CleanService.DeleteAsync(safe, progress, ct)
                    : await CleanService.RecycleAsync(safe, clean.BatchSize, progress, ct);
                using var dbC = new HashCacheDb(dbPath);
                dbC.LogOps(clean.Permanent ? "永久删除" : "回收站", clean.Months,
                    $"删除 {cleanRet.Deleted:N0} / 缺失 {cleanRet.Missing:N0} / 失败 {cleanRet.Failed.Count:N0}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                progress?.Report(new ProgressInfo("clean", 0, 0, $"阶段失败：{ex.Message}"));
            }
        }

        // 3. 提升
        if (doPromote && promote is not null)
        {
            try
            {
                var order = promote.Order.Split(',',
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                if (order.Count == 0) order = new List<string> { "0", "720", "198" };
                var total = snapshot.Sum(r => r.KeepVariants.Count);
                progress?.Report(new ProgressInfo("promote", 0, total));
                promoteRet = await PromoteService.PromoteAsync(
                    picRoot, snapshot, order, promote.UseMove, progress, ct);
                using var dbP = new HashCacheDb(dbPath);
                dbP.LogOps("promote", promote.UseMove ? "移动" : "复制",
                    $"成功 {promoteRet.Promoted:N0} / 跳过 {promoteRet.Skipped:N0} / 失败 {promoteRet.Failed.Count:N0}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                progress?.Report(new ProgressInfo("promote", 0, 0, $"阶段失败：{ex.Message}"));
            }
        }

        // 4. 去重（含哈希扫描，两段合并为一段执行）
        if (doDedup && dedup is not null)
        {
            try
            {
                using var dbD = new HashCacheDb(dbPath, dedup.Rebuild);
                var dirs = DedupService.ResolveScope(picRoot, dedup.Scope);
                progress?.Report(new ProgressInfo("dedup", 0, 0, "哈希扫描…"));
                dedupReport = await DedupService.ScanAsync(
                    dbD, dirs, dedup.MinSize, dedup.Threads, progress, ct);
                progress?.Report(new ProgressInfo("dedup", 0, 0, "执行硬链接…"));
                dedupRet = await DedupService.ExecuteAsync(dbD, dedupReport.GroupList, progress, ct);
                dbD.LogOps("dedup", dedup.Scope,
                    $"链接 {dedupRet.Linked:N0} / 已链接 {dedupRet.AlreadyLinked:N0} / 失败 {dedupRet.Failed.Count:N0}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                progress?.Report(new ProgressInfo("dedup", 0, 0, $"阶段失败：{ex.Message}"));
            }
        }

        return new WorkflowResult(cleanRet, promoteRet, dedupRet, dedupReport, snapshot);
    }

    private static IEnumerable<string>? UiMonths(string? a, string? b)
        => UiMonthsOf(a) ?? UiMonthsOf(b);

    private static IEnumerable<string>? UiMonthsOf(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return null;
        return input.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}
```

- [ ] **Step 2: svc-test 追加验证段**（测试目录：构造 Safe/Keep 变体/重复内容，一键执行三操作）

在 Program.cs 末尾追加：

```csharp
// 6. WorkflowService 一键编排（测试目录：先造数据）
var wRoot = Path.Combine(Path.GetTempPath(), "qqd-test", "Pic");
var wDb = Path.Combine(Path.GetTempPath(), "qqd-workflow.db");
File.Delete(wDb);
var wt = Path.Combine(wRoot, "2025-02");
if (Directory.Exists(wt)) Directory.Delete(wt, true);
Directory.CreateDirectory(Path.Combine(wt, "Ori"));
Directory.CreateDirectory(Path.Combine(wt, "Thumb"));
var wx = new byte[30000];
Random.Shared.NextBytes(wx);
File.WriteAllBytes(Path.Combine(wt, "Ori", "w_orig.jpg"), wx);          // 有 Ori
File.WriteAllBytes(Path.Combine(wt, "Thumb", "w_orig_0.jpg"), wx);      // safe
File.WriteAllBytes(Path.Combine(wt, "Thumb", "w_noori_720.png"), wx);   // keep 无 Ori 基名（可提升）
File.WriteAllBytes(Path.Combine(wt, "Thumb", "w_keep_0.jpg"), wx);      // keep 无 Ori 基名（有变体，可提升）

using (var wdb = new HashCacheDb(wDb, rebuild: true)) { }
var wres = await WorkflowService.ExecuteAsync(wRoot, wDb,
    doClean: true, doPromote: true, doDedup: true,
    new CleanOptions(false, "2025-02", 100),
    new PromoteOptions("0,720,198", false, "2025-02"),
    new DedupOptions("ori", 1, 4, false),
    new Progress<ProgressInfo>(p => Console.WriteLine($"  流程进度: {p.Stage} {p.Done}/{p.Total} {p.Extra}")),
    CancellationToken.None);
Console.WriteLine($"Workflow: 清理删={wres.Clean?.Deleted} 提升={wres.Promote?.Promoted} 去重链接={wres.Dedup?.Linked}");
var wVerifyClean = CleanService.VerifyRemaining(wRoot, wres.Snapshot.Where(r => r.Month == "2025-02").ToList());
foreach (var v in wVerifyClean) Console.WriteLine($"  workflow 清理复核 {v.Month}: {(v.Ok ? "OK" : "DIFF")} 剩={v.Remain} 期={v.Expected}");
var wPromote = PromoteService.Verify(wRoot, wres.Snapshot.Where(r => r.Month == "2025-02").ToList());
Console.WriteLine($"  workflow 提升复核: 前={wPromote.Before} 后={wPromote.After}");
var wDedup = DedupService.Verify(new List<string> { Path.Combine(wt, "Ori") });
Console.WriteLine($"  workflow 去重复核: 缺失={wDedup.Missing} nlink>1={wDedup.NlinkMulti}");
```

- [ ] **Step 3: 运行验证**

Run: `dotnet run -c Release`（workdir: `%TEMP%\svc-test`）
Expected: `Workflow: 清理删=1 提升=2 去重链接=1`；清理复核 OK；提升复核 前=2 后=0；去重复核 缺失=0 nlink>1=1；流程进度含 scan/clean/promote/dedup 阶段

- [ ] **Step 4: 构建 GUI 工程验证**

Run: VS MSBuild
Expected: 成功

---

### Task 5: AppState.StateChanged 事件 + RightPanelControl（右侧信息栏）

**Files:**
- Modify: `Common\AppState.cs`
- Create: `Controls\RightPanelControl.xaml` / `.xaml.cs`

**Interfaces:**
- Consumes: HashCacheDb（LoadDataSources/GetStats/LoadOps）、Settings.ResolveDataRoot/ResolvePicRoot、DriveInfo
- Produces: `AppState.StateChanged`（静态事件，扫描/操作完成时触发）、RightPanelControl 公共方法 `Refresh()`、`event Action? RefreshRequested`（快捷"重新扫描"按钮点击，交由页面执行）

- [ ] **Step 1: AppState 加事件**

```csharp
public static class AppState
{
    public static Settings Settings { get; set; } = Settings.Load();
    public static nint WindowHandle { get; set; }

    /// <summary>数据源/DB/扫描状态变化时触发（首页扫描完成、工作台执行完成等）。</summary>
    public static event Action? StateChanged;

    public static void NotifyStateChanged() => StateChanged?.Invoke();
}
```

- [ ] **Step 2: RightPanelControl.xaml**（四段 StackPanel：数据源/数据库/扫描状态与空间/最近操作）

```xml
<UserControl
    x:Class="QQDataOptimizer.Controls.RightPanelControl"
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:controls="using:QQDataOptimizer.Controls">

    <ScrollViewer VerticalScrollBarVisibility="Auto">
        <StackPanel Spacing="12" Padding="12">
            <TextBlock Text="数据源" FontWeight="SemiBold" />
            <TextBlock x:Name="DataRootText" FontSize="12" TextWrapping="Wrap" Foreground="{ThemeResource TextFillColorSecondaryBrush}" />
            <TextBlock x:Name="PicStatusText" FontSize="12" TextWrapping="Wrap" />
            <TextBlock x:Name="EmojiStatusText" FontSize="12" TextWrapping="Wrap" Foreground="{ThemeResource TextFillColorSecondaryBrush}" />
            <TextBlock x:Name="VideoStatusText" FontSize="12" TextWrapping="Wrap" Foreground="{ThemeResource TextFillColorSecondaryBrush}" />

            <TextBlock Text="数据库" FontWeight="SemiBold" Margin="0,8,0,0" />
            <TextBlock x:Name="DbPathText" FontSize="12" TextWrapping="Wrap" />
            <TextBlock x:Name="DbStatsText" FontSize="12" TextWrapping="Wrap" Foreground="{ThemeResource TextFillColorSecondaryBrush}" />

            <TextBlock Text="扫描状态" FontWeight="SemiBold" Margin="0,8,0,0" />
            <TextBlock x:Name="ScanStateText" FontSize="12" TextWrapping="Wrap" />
            <Button x:Name="RescanButton" Content="重新扫描" Click="RescanButton_Click" HorizontalAlignment="Stretch" Margin="0,4,0,0" />

            <TextBlock Text="空间" FontWeight="SemiBold" Margin="0,8,0,0" />
            <TextBlock x:Name="DriveText" FontSize="12" TextWrapping="Wrap" Foreground="{ThemeResource TextFillColorSecondaryBrush}" />

            <TextBlock Text="最近操作" FontWeight="SemiBold" Margin="0,8,0,0" />
            <ItemsControl x:Name="OpsList">
                <ItemsControl.ItemTemplate>
                    <DataTemplate x:DataType="controls:OpsLine">
                        <StackPanel Spacing="2">
                            <TextBlock Text="{x:Bind Time}" FontSize="11" />
                            <TextBlock Text="{x:Bind Detail}" FontSize="11" TextWrapping="Wrap" Foreground="{ThemeResource TextFillColorSecondaryBrush}" />
                        </StackPanel>
                    </DataTemplate>
                </ItemsControl.ItemTemplate>
            </ItemsControl>
        </StackPanel>
    </ScrollViewer>
</UserControl>
```

- [ ] **Step 3: RightPanelControl.xaml.cs**

```csharp
using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using QQDataOptimizer.Common;
using QQDataOptimizer.Services;

namespace QQDataOptimizer.Controls;

public sealed partial class RightPanelControl : UserControl
{
    public record OpsLine(string Time, string Detail);

    public event Action? RefreshRequested;

    public RightPanelControl()
    {
        InitializeComponent();
        Refresh();
    }

    /// <summary>刷新全部信息段（数据源/DB/扫描状态/空间/最近操作）。</summary>
    public void Refresh()
    {
        var s = AppState.Settings;
        DataRootText.Text = string.IsNullOrWhiteSpace(s.ResolveDataRoot())
            ? "未设置（请在首页选择）" : s.ResolveDataRoot();
        var dbPath = s.ResolveDbPath();

        try
        {
            using var db = new HashCacheDb(dbPath);
            var sources = db.LoadDataSources();
            if (sources.TryGetValue("pic", out var pic))
            {
                PicStatusText.Text =
                    $"● Pic　{pic.Files:N0} 文件　已扫描 {pic.ScannedAt:MM-dd HH:mm}";
                ScanStateText.Text =
                    $"最近扫描：{pic.ScannedAt:yyyy-MM-dd HH:mm}\n文件 {pic.Files:N0}\n目录 {pic.Root}";
            }
            else
            {
                PicStatusText.Text = "○ Pic　未扫描（请先扫描）";
                ScanStateText.Text = "⚠ 尚未扫描，请先在首页扫描";
            }
            EmojiStatusText.Text = "○ Emoji　未纳入（预留）";
            VideoStatusText.Text = "○ Video　未纳入（预留）";

            var (hash, ops) = db.GetStats();
            DbPathText.Text = dbPath;
            DbStatsText.Text = $"哈希缓存 {hash:N0} 条　操作历史 {ops:N0} 条";
            try
            {
                DbStatsText.Text += $"　{UiFormat.Bytes(new FileInfo(dbPath).Length)}";
            }
            catch { }

            OpsList.ItemsSource = null;
            var rows = new ObservableCollection<OpsLine>();
            foreach (var e in db.LoadOps(5))
                rows.Add(new OpsLine(e.Time.ToString("MM-dd HH:mm"), e.Detail));
            OpsList.ItemsSource = rows;
        }
        catch (Exception ex)
        {
            DbPathText.Text = dbPath;
            DbStatsText.Text = $"数据库不可用：{ex.Message}";
        }

        try
        {
            var picRoot = s.ResolvePicRoot();
            if (!string.IsNullOrWhiteSpace(picRoot) && Directory.Exists(picRoot))
            {
                var info = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(picRoot)) ?? "");
                DriveText.Text = $"可用 {UiFormat.Bytes(info.AvailableFreeSpace)} / 共 {UiFormat.Bytes(info.TotalSize)}";
            }
            else
            {
                DriveText.Text = "";
            }
        }
        catch
        {
            DriveText.Text = "";
        }
    }

    private void RescanButton_Click(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke();
}
```

注意：`UiFormat` 需 `using QQDataOptimizer.Common;`（已含）。

- [ ] **Step 4: 构建验证**

Run: VS MSBuild
Expected: 成功

---

### Task 6: MainWindow 三栏布局 + 960×600 + 三页导航

**Files:**
- Modify: `MainWindow.xaml` / `.xaml.cs`

**Interfaces:**
- Consumes: OverviewPage/WorkbenchPage/SettingsPage、RightPanelControl
- Produces: 三栏 Grid；导航 3 项（首页/工作台/设置，Tag 0/1/2）；窗口 960×600；右栏"重新扫描"事件 → 切到首页并触发其扫描（通过 Frame 导航 + 页面事件）

- [ ] **Step 1: MainWindow.xaml**

```xml
<Window ...>
    <Grid>
        <Grid.ColumnDefinitions>
            <ColumnDefinition Width="160" />
            <ColumnDefinition Width="*" />
            <ColumnDefinition Width="230" />
        </Grid.ColumnDefinitions>
        <NavigationView x:Name="Nav" Grid.Column="0" IsBackButtonVisible="Collapsed"
                        PaneDisplayMode="Left" OpenPaneLength="160" IsPaneToggleButtonVisible="False"
                        SelectionChanged="Nav_SelectionChanged" Loaded="Nav_Loaded">
            <NavigationView.MenuItems>
                <NavigationViewItem Content="首页" Tag="0">
                    <NavigationViewItem.Icon><SymbolIcon Symbol="Home" /></NavigationViewItem.Icon>
                </NavigationViewItem>
                <NavigationViewItem Content="工作台" Tag="1">
                    <NavigationViewItem.Icon><SymbolIcon Symbol="Manage" /></NavigationViewItem.Icon>
                </NavigationViewItem>
                <NavigationViewItem Content="设置" Tag="2">
                    <NavigationViewItem.Icon><SymbolIcon Symbol="Setting" /></NavigationViewItem.Icon>
                </NavigationViewItem>
            </NavigationView.MenuItems>
        </NavigationView>
        <Frame x:Name="ContentFrame" Grid.Column="1" />
        <controls:RightPanelControl x:Name="RightPanel" Grid.Column="2"
                                    RefreshRequested="RightPanel_RefreshRequested" />
    </Grid>
</Window>
```

（根元素加 `xmlns:controls="using:QQDataOptimizer.Controls"`；验证 Symbol "Manage" 存在，若 XamlCompiler 报错改用 "List"）

- [ ] **Step 2: MainWindow.xaml.cs**

```csharp
public sealed partial class MainWindow : Window
{
    private readonly Type[] _pages = new Type[]
    {
        typeof(OverviewPage), typeof(WorkbenchPage), typeof(SettingsPage),
    };
    private OverviewPage? _overview;

    public MainWindow()
    {
        InitializeComponent();
        Title = "QQDataOptimizer";
        AppState.WindowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        AppWindow.Resize(new Windows.Graphics.SizeInt32(960, 600));
        AppState.StateChanged += () => RightPanel.Refresh();
        Navigate(0);
    }

    private void Nav_Loaded(object sender, RoutedEventArgs e)
    {
        Nav.SelectedItem = Nav.MenuItems[0];
    }

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer is NavigationViewItem item
            && int.TryParse((string)item.Tag, out var index))
            Navigate(index);
    }

    private void Navigate(int index)
    {
        if (index < 0 || index >= _pages.Length)
            return;
        var page = ContentFrame.Navigate(_pages[index]) ? ContentFrame.Content as FrameworkElement : null;
        _overview = page as OverviewPage;
        RightPanel.Refresh();
    }

    private void RightPanel_RefreshRequested(object sender, EventArgs e)
    {
        Navigate(0);
        _overview?.RequestScan();
    }
}
```

注意：`WindowNative` 在 WinRT.Interop；`AppWindow` 需 `using Microsoft.UI.Windowing;`。

- [ ] **Step 3: 构建验证**

Run: VS MSBuild
Expected: 成功（若 Symbol "Manage" 不存在则替换）

---

### Task 7: 首页改版（OverviewPage：数据源/DB 卡片 + 扫描按钮）

**Files:**
- Modify: `Views\OverviewPage.xaml` / `.xaml.cs`
- Modify: `Views\OverviewViewModel.cs`（重写）

**Interfaces:**
- Consumes: ScanStateService、HashCacheDb（GetStats/LoadDataSources）、Settings.ResolveDataRoot/ResolveDbPath、AppState
- Produces: `public void RequestScan()`（右栏快捷入口）、`ObservableCollection<OpsRow> Ops`、DataRoot/DataSourceText/DbInfoText 等绑定属性

- [ ] **Step 1: OverviewViewModel.cs 重写**

```csharp
using System.Collections.ObjectModel;
using QQDataOptimizer.Common;
using QQDataOptimizer.Services;

namespace QQDataOptimizer.Views;

public record OpsRow(string Time, string Action, string Mode, string Detail);

/// <summary>首页 VM：数据源/DB 信息 + 扫描入口。</summary>
public sealed class OverviewViewModel : TaskViewModelBase
{
    private string _dataRoot = AppState.Settings.ResolveDataRoot();
    private string _dataSourceText = "";
    private string _dbInfoText = "";
    private bool _isScanned;
    private string _lastScanText = "";
    private bool _scanBusy;

    public OverviewViewModel()
    {
        ScanCommand = new AsyncRelayCommand(_ => ScanAsync(), _ => !IsBusy);
        BrowseCommand = new AsyncRelayCommand(async _ => await BrowseAsync());
        RefreshCommand = new RelayCommand(_ => RefreshAll());
        ExportCommand = new AsyncRelayCommand(_ => ExportCsvAsync(), _ => !IsBusy && Snapshot.Count > 0);
    }

    public ObservableCollection<OpsRow> Ops { get; } = new();

    public List<MonthScanResult> Snapshot { get; private set; } = new();

    public AsyncRelayCommand ScanCommand { get; }
    public AsyncRelayCommand BrowseCommand { get; }
    public RelayCommand RefreshCommand { get; }
    public AsyncRelayCommand ExportCommand { get; }

    public string DataRoot
    {
        get => _dataRoot;
        set { if (SetProperty(ref _dataRoot, value)) { AppState.Settings.DataRoot = _dataRoot; AppState.Settings.Save(); RefreshAll(); } }
    }

    public string DataSourceText { get => _dataSourceText; private set => SetProperty(ref _dataSourceText, value); }
    public string DbInfoText { get => _dbInfoText; private set => SetProperty(ref _dbInfoText, value); }
    public bool IsScanned { get => _isScanned; private set => SetProperty(ref _isScanned, value); }
    public string LastScanText { get => _lastScanText; private set => SetProperty(ref _lastScanText, value); }

    public void Init() => RefreshAll();

    /// <summary>右侧栏快捷扫描入口。</summary>
    public void RequestScan() => ScanCommand.Execute(null);

    private void RefreshAll()
    {
        RefreshDataSources();
        RefreshDb();
        RefreshOps();
        OnPropertyChanged(nameof(DataRoot));
    }

    private void RefreshDataSources()
    {
        var picRoot = AppState.Settings.ResolvePicRoot();
        if (string.IsNullOrWhiteSpace(_dataRoot) || !Directory.Exists(_dataRoot))
        {
            DataSourceText = "未设置（请选择数据根目录）";
            IsScanned = false;
            return;
        }
        try
        {
            using var db = new HashCacheDb(AppState.Settings.ResolveDbPath());
            var sources = db.LoadDataSources();
            if (sources.TryGetValue("pic", out var pic))
            {
                DataSourceText =
                    $"Pic（{pic.Files:N0} 文件）已扫描 {pic.ScannedAt:yyyy-MM-dd HH:mm}\n" +
                    $"Emoji / Video：未纳入（预留）";
                LastScanText = $"最近扫描：{pic.ScannedAt:yyyy-MM-dd HH:mm}";
                IsScanned = true;
            }
            else
            {
                DataSourceText = $"Pic（目录 {picRoot}）\nEmoji / Video：未纳入（预留）";
                LastScanText = "尚未扫描";
                IsScanned = false;
            }
        }
        catch (Exception ex)
        {
            DataSourceText = $"读取数据源状态失败：{ex.Message}";
            IsScanned = false;
        }
    }

    private void RefreshDb()
    {
        var dbPath = AppState.Settings.ResolveDbPath();
        try
        {
            using var db = new HashCacheDb(dbPath);
            var (hash, ops) = db.GetStats();
            var size = UiFormat.Bytes(new FileInfo(dbPath).Length);
            DbInfoText = $"{dbPath}\n哈希缓存 {hash:N0} 条　操作历史 {ops:N0} 条　{size}";
        }
        catch (Exception ex)
        {
            DbInfoText = $"{dbPath}\n（数据库不可用：{ex.Message}）";
        }
    }

    private void RefreshOps()
    {
        Ops.Clear();
        try
        {
            using var db = new HashCacheDb(AppState.Settings.ResolveDbPath());
            foreach (var e in db.LoadOps(20))
                Ops.Add(new OpsRow(e.Time.ToString("yyyy-MM-dd HH:mm:ss"), e.Action, e.Mode, e.Detail));
        }
        catch { }
    }

    private async Task ScanAsync()
    {
        var root = AppState.Settings.ResolvePicRoot();
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            EmitLog("错误：Pic 目录不存在，请先在设置/首页设置数据根目录。");
            return;
        }
        var ct = BeginRun();
        try
        {
            EmitLog($"扫描 {root} ……");
            Snapshot = await ScanStateService.ScanAllAsync(
                root, UiFormat.ParseMonths(AppState.Settings.Months),
                AppState.Settings.ResolveDbPath(), ProgressAdapter(), ct);
            EmitLog($"扫描完成：{Snapshot.Count} 个月。");
            AppState.NotifyStateChanged();
        }
        catch (OperationCanceledException)
        {
            EmitLog("扫描已取消。");
        }
        catch (Exception ex)
        {
            EmitLog($"扫描失败：{ex.Message}");
        }
        finally
        {
            EndRun();
            RefreshAll();
        }
    }

    private async Task BrowseAsync()
    {
        var picker = new Windows.Storage.Pickers.FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, AppState.WindowHandle);
        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null)
            DataRoot = folder.Path;
    }

    private async Task ExportCsvAsync()
    {
        if (Snapshot.Count == 0) return;
        var picker = new Windows.Storage.Pickers.FileSavePicker();
        picker.FileTypeChoices.Add("CSV 文件", new List<string> { ".csv" });
        picker.SuggestedFileName = $"扫描统计_{DateTime.Now:yyyyMMdd_HHmmss}";
        WinRT.Interop.InitializeWithWindow.Initialize(picker, AppState.WindowHandle);
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("月份,Ori基名,Thumb总数,Safe数,Keep数,Safe大小,Keep大小");
        foreach (var r in Snapshot)
            sb.AppendLine($"{r.Month},{r.OriCount},{r.Safe.Count + r.Keep.Count},{r.Safe.Count},{r.Keep.Count},{r.SafeBytes},{r.KeepBytes}");
        await File.WriteAllTextAsync(file.Path, sb.ToString(), System.Text.Encoding.UTF8);
        EmitLog($"已导出 {file.Path}（{Snapshot.Count} 行）。");
    }
}
```

- [ ] **Step 2: OverviewPage.xaml**（标题 + 数据源卡片 + DB 卡片 + 扫描按钮 + 提示 + 进度日志控件）

```xml
<Page ... xmlns:controls="using:QQDataOptimizer.Controls">
    <Grid Margin="20" RowSpacing="12">
        <Grid.RowDefinitions>
            <RowDefinition Height="Auto" />
            <RowDefinition Height="Auto" />
            <RowDefinition Height="Auto" />
            <RowDefinition Height="Auto" />
            <RowDefinition Height="*" />
        </Grid.RowDefinitions>

        <TextBlock Grid.Row="0" Text="首页" Style="{StaticResource TitleTextBlockStyle}" />

        <StackPanel Grid.Row="1" Spacing="8">
            <TextBlock Text="数据源" FontWeight="SemiBold" />
            <Grid ColumnSpacing="8">
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width="*" />
                    <ColumnDefinition Width="Auto" />
                    <ColumnDefinition Width="Auto" />
                </Grid.ColumnDefinitions>
                <TextBox Grid.Column="0" Text="{x:Bind VM.DataRoot, Mode=TwoWay}" PlaceholderText="nt_data 根目录（Pic/Emoji/Video 的父目录）" />
                <Button Grid.Column="1" Content="浏览…" Command="{x:Bind VM.BrowseCommand}" />
                <Button Grid.Column="2" Content="刷新" Command="{x:Bind VM.RefreshCommand}" />
            </Grid>
            <TextBlock Text="{x:Bind VM.DataSourceText, Mode=OneWay}" FontSize="12" Foreground="{ThemeResource TextFillColorSecondaryBrush}" />
        </StackPanel>

        <StackPanel Grid.Row="2" Spacing="8">
            <TextBlock Text="数据库" FontWeight="SemiBold" />
            <TextBlock Text="{x:Bind VM.DbInfoText, Mode=OneWay}" FontSize="12" TextWrapping="Wrap" />
        </StackPanel>

        <StackPanel Grid.Row="3" Spacing="8">
            <Grid ColumnSpacing="8">
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width="Auto" />
                    <ColumnDefinition Width="Auto" />
                    <ColumnDefinition Width="Auto" />
                </Grid.ColumnDefinitions>
                <Button Grid.Column="0" Content="扫描 Pic" Command="{x:Bind VM.ScanCommand}" />
                <Button Grid.Column="1" Content="导出统计 CSV" Command="{x:Bind VM.ExportCommand}" />
                <Button Grid.Column="2" Content="取消" Command="{x:Bind VM.CancelCommand}" />
            </Grid>
            <TextBlock Text="{x:Bind VM.LastScanText, Mode=OneWay}" FontSize="12" Foreground="{ThemeResource TextFillColorSecondaryBrush}" />
            <TextBlock Text="先扫描才能进行其他操作：工作台的清理/提升/去重会在执行前自动刷新扫描结果（约 1 秒），此处可手动扫描预览。"
                       FontSize="12" Foreground="{ThemeResource TextFillColorSecondaryBrush}" TextWrapping="Wrap" />
        </StackPanel>

        <controls:TaskProgressControl Grid.Row="4" x:Name="ProgressControl" />
    </Grid>
</Page>
```

- [ ] **Step 3: OverviewPage.xaml.cs**（保留 VM 订阅转发 + RequestScan）

```csharp
public sealed partial class OverviewPage : Page
{
    public OverviewViewModel VM { get; } = new();

    public OverviewPage()
    {
        InitializeComponent();
        VM.Log += line => ProgressControl.Log(line);
        VM.ProgressReport += p => ProgressControl.SetProgress(p);
        VM.Init();
    }

    /// <summary>右侧栏"重新扫描"调用。</summary>
    public void RequestScan() => VM.RequestScan();
}
```

- [ ] **Step 4: 构建验证**

Run: VS MSBuild
Expected: 成功

---

### Task 8: 工作台（WorkbenchPage：一键执行）+ 设置页微调 + 删除旧四页

**Files:**
- Create: `Views\WorkbenchViewModel.cs`
- Create: `Views\WorkbenchPage.xaml` / `.xaml.cs`
- Modify: `Views\SettingsPage.xaml`（加 DataRoot 字段）
- Modify: `Views\SettingsViewModel.cs`（加 DataRoot）
- Delete: `Views\ScanPage.*`、`Views\CleanPage.*`、`Views\PromotePage.*`、`Views\DedupPage.*` 及四个 VM

**Interfaces:**
- Consumes: WorkflowService、Settings
- Produces: WorkbenchViewModel（DoClean/DoPromote/DoDedup 布尔、各参数、ExecuteCommand、ResultText）

- [ ] **Step 1: WorkbenchViewModel.cs**

```csharp
using QQDataOptimizer.Common;
using QQDataOptimizer.Services;

namespace QQDataOptimizer.Views;

/// <summary>工作台 VM：一键执行 清理/提升/去重（复选框组合）。</summary>
public sealed class WorkbenchViewModel : TaskViewModelBase
{
    private bool _doClean = true;
    private bool _doPromote = true;
    private bool _doDedup = true;
    private int _cleanMode;
    private string _months = AppState.Settings.Months;
    private string _promoteOrder = AppState.Settings.PromoteOrder;
    private bool _promoteMove = AppState.Settings.PromoteMove;
    private string _dedupScope = AppState.Settings.DedupScope;
    private string _minSize = AppState.Settings.DedupMinSize.ToString();
    private string _threads = AppState.Settings.DedupThreads.ToString();
    private bool _rebuildCache;
    private string _resultText = "";

    public WorkbenchViewModel()
    {
        ExecuteCommand = new AsyncRelayCommand(_ => ExecuteAsync(), _ => !IsBusy);
    }

    public AsyncRelayCommand ExecuteCommand { get; }

    public bool DoClean { get => _doClean; set => SetProperty(ref _doClean, value); }
    public bool DoPromote { get => _doPromote; set => SetProperty(ref _doPromote, value); }
    public bool DoDedup { get => _doDedup; set => SetProperty(ref _doDedup, value); }
    public string Months { get => _months; set => SetProperty(ref _months, value); }
    public int CleanMode { get => _cleanMode; set => SetProperty(ref _cleanMode, value); }
    public string PromoteOrder { get => _promoteOrder; set => SetProperty(ref _promoteOrder, value); }
    public bool PromoteMove { get => _promoteMove; set => SetProperty(ref _promoteMove, value); }
    public string DedupScope { get => _dedupScope; set => SetProperty(ref _dedupScope, value); }
    public int DedupScopeIndex
    {
        get => _dedupScope switch { "emoji" => 1, "video" => 2, "all" => 3, _ => 0 };
        set => SetProperty(ref _dedupScope, value switch { 1 => "emoji", 2 => "video", 3 => "all", _ => "ori" });
    }
    public string MinSizeText { get => _minSize; set => SetProperty(ref _minSize, value); }
    public string ThreadsText { get => _threads; set => SetProperty(ref _threads, value); }
    public bool RebuildCache { get => _rebuildCache; set => SetProperty(ref _rebuildCache, value); }
    public string ResultText { get => _resultText; private set => SetProperty(ref _resultText, value); }

    private async Task ExecuteAsync()
    {
        var picRoot = AppState.Settings.ResolvePicRoot();
        if (string.IsNullOrWhiteSpace(picRoot) || !Directory.Exists(picRoot))
        {
            EmitLog("错误：Pic 目录不存在，请先在首页设置数据根目录。");
            return;
        }
        if (!DoClean && !DoPromote && !DoDedup)
        {
            EmitLog("错误：请至少勾选一个操作。");
            return;
        }
        if (!long.TryParse(MinSizeText.Trim(), out var minSize) || minSize < 0)
        {
            EmitLog("错误：去重最小大小需为非负整数。");
            return;
        }
        if (!int.TryParse(ThreadsText.Trim(), out var threads) || threads < 1)
        {
            EmitLog("错误：去重线程数需为正整数。");
            return;
        }

        var ct = BeginRun();
        ResultText = "";
        try
        {
            EmitLog($"开始执行优化：清理={(DoClean ? "是" : "否")} 提升={(DoPromote ? "是" : "否")} 去重={(DoDedup ? "是" : "否")}");
            var r = await WorkflowService.ExecuteAsync(picRoot,
                AppState.Settings.ResolveDbPath(),
                DoClean, DoPromote, DoDedup,
                new CleanOptions(CleanMode == 1, Months, AppState.Settings.BatchSize),
                new PromoteOptions(PromoteOrder, PromoteMove, Months),
                new DedupOptions(DedupScope, minSize, threads, RebuildCache),
                ProgressAdapter(), ct);

            var lines = new List<string>();
            if (r.Clean is not null)
                lines.Add($"清理：删除 {r.Clean.Deleted:N0} / 缺失 {r.Clean.Missing:N0} / 失败 {r.Clean.Failed.Count:N0}");
            if (r.Promote is not null)
                lines.Add($"提升：成功 {r.Promote.Promoted:N0} / 跳过 {r.Promote.Skipped:N0} / 失败 {r.Promote.Failed.Count:N0}");
            if (r.Dedup is not null && r.DedupReport is not null)
                lines.Add($"去重：{r.DedupReport.Groups:N0} 组 / 链接 {r.Dedup.Linked:N0} / 已链接 {r.Dedup.AlreadyLinked:N0} / 可释放 {UiFormat.Bytes(r.DedupReport.DupBytes)}");
            ResultText = string.Join("\n", lines);
            EmitLog(ResultText.Replace("\n", "；"));
            EmitLog("执行完成。");
            AppState.NotifyStateChanged();
        }
        catch (OperationCanceledException)
        {
            EmitLog("执行已取消。");
        }
        catch (Exception ex)
        {
            EmitLog($"执行失败：{ex.Message}");
        }
        finally
        {
            EndRun();
        }
    }
}
```

- [ ] **Step 2: WorkbenchPage.xaml**（选项表单 + 执行按钮 + 进度日志 + 结果）

```xml
<Page ... xmlns:controls="using:QQDataOptimizer.Controls">
    <Grid Margin="20" RowSpacing="12">
        <Grid.RowDefinitions>
            <RowDefinition Height="Auto" />
            <RowDefinition Height="Auto" />
            <RowDefinition Height="Auto" />
            <RowDefinition Height="*" />
        </Grid.RowDefinitions>

        <TextBlock Grid.Row="0" Text="工作台" Style="{StaticResource TitleTextBlockStyle}" />

        <StackPanel Grid.Row="1" Spacing="8">
            <TextBlock Text="范围　月份：" FontSize="12" />
            <TextBox Text="{x:Bind VM.Months, Mode=TwoWay}" PlaceholderText="留空=全部，逗号分隔" Width="220" HorizontalAlignment="Left" />

            <CheckBox IsChecked="{x:Bind VM.DoClean, Mode=TwoWay}" Content="清理 Thumb" />
            <Grid Margin="28,0,0,0" ColumnSpacing="8">
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width="Auto" />
                    <ColumnDefinition Width="Auto" />
                </Grid.ColumnDefinitions>
                <TextBlock Grid.Column="0" Text="模式：" VerticalAlignment="Center" FontSize="12" />
                <ComboBox Grid.Column="1" SelectedIndex="{x:Bind VM.CleanMode, Mode=TwoWay}" MinWidth="140">
                    <ComboBoxItem Content="回收站（可恢复）" />
                    <ComboBoxItem Content="永久删除" />
                </ComboBox>
            </Grid>

            <CheckBox IsChecked="{x:Bind VM.DoPromote, Mode=TwoWay}" Content="Promote 提升" />
            <Grid Margin="28,0,0,0" ColumnSpacing="8">
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width="Auto" />
                    <ColumnDefinition Width="160" />
                    <ColumnDefinition Width="Auto" />
                </Grid.ColumnDefinitions>
                <TextBlock Grid.Column="0" Text="选档顺序：" VerticalAlignment="Center" FontSize="12" />
                <TextBox Grid.Column="1" Text="{x:Bind VM.PromoteOrder, Mode=TwoWay}" />
                <ToggleSwitch Grid.Column="2" Header="移动（默认复制）" IsOn="{x:Bind VM.PromoteMove, Mode=TwoWay}" />
            </Grid>

            <CheckBox IsChecked="{x:Bind VM.DoDedup, Mode=TwoWay}" Content="内容去重（硬链接）" />
            <Grid Margin="28,0,0,0" ColumnSpacing="8">
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width="Auto" />
                    <ColumnDefinition Width="120" />
                    <ColumnDefinition Width="Auto" />
                    <ColumnDefinition Width="80" />
                    <ColumnDefinition Width="Auto" />
                    <ColumnDefinition Width="80" />
                    <ColumnDefinition Width="Auto" />
                </Grid.ColumnDefinitions>
                <TextBlock Grid.Column="0" Text="范围：" VerticalAlignment="Center" FontSize="12" />
                <ComboBox Grid.Column="1" SelectedIndex="{x:Bind VM.DedupScopeIndex, Mode=TwoWay}">
                    <ComboBoxItem Content="Ori" />
                    <ComboBoxItem Content="Emoji" />
                    <ComboBoxItem Content="Video" />
                    <ComboBoxItem Content="全部" />
                </ComboBox>
                <TextBlock Grid.Column="2" Text="最小(B)：" VerticalAlignment="Center" FontSize="12" />
                <TextBox Grid.Column="3" Text="{x:Bind VM.MinSizeText, Mode=TwoWay}" />
                <TextBlock Grid.Column="4" Text="线程：" VerticalAlignment="Center" FontSize="12" />
                <TextBox Grid.Column="5" Text="{x:Bind VM.ThreadsText, Mode=TwoWay}" />
                <ToggleSwitch Grid.Column="6" Header="重建缓存" IsOn="{x:Bind VM.RebuildCache, Mode=TwoWay}" />
            </Grid>
        </StackPanel>

        <StackPanel Grid.Row="2" Spacing="8">
            <Grid ColumnSpacing="8">
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width="Auto" />
                    <ColumnDefinition Width="Auto" />
                </Grid.ColumnDefinitions>
                <Button Grid.Column="0" Content="执行优化" Command="{x:Bind VM.ExecuteCommand}" />
                <Button Grid.Column="1" Content="取消" Command="{x:Bind VM.CancelCommand}" />
            </Grid>
            <TextBlock Text="{x:Bind VM.ResultText, Mode=OneWay}" FontWeight="SemiBold" TextWrapping="Wrap" />
        </StackPanel>

        <controls:TaskProgressControl Grid.Row="3" x:Name="ProgressControl" />
    </Grid>
</Page>
```

注意 DedupScopeIndex：为简化，WorkbenchViewModel 增加 `DedupScopeIndex`（int，0=ori/1=emoji/2=video/3=all），执行时映射回 scope 字符串。

- [ ] **Step 3: WorkbenchPage.xaml.cs**

```csharp
public sealed partial class WorkbenchPage : Page
{
    public WorkbenchViewModel VM { get; } = new();

    public WorkbenchPage()
    {
        InitializeComponent();
        VM.Log += line => ProgressControl.Log(line);
        VM.ProgressReport += p => ProgressControl.SetProgress(p);
    }
}
```

- [ ] **Step 4: 设置页加 DataRoot 字段**（SettingsViewModel + SettingsPage 各加一行）

SettingsViewModel 构造与属性：
```csharp
private string _dataRoot;
// 构造中: _dataRoot = s.DataRoot;
public string DataRoot { get => _dataRoot; set => SetProperty(ref _dataRoot, value); }
// Save(): s.DataRoot = DataRoot.Trim();
```
SettingsPage 第一行（Pic 根目录上方）：
```xml
<TextBlock Grid.Row="0" Grid.Column="0" Text="数据根目录" VerticalAlignment="Center" />
<TextBox Grid.Row="0" Grid.Column="1" Text="{x:Bind VM.DataRoot, Mode=TwoWay}" />
```
（原 Pic 根目录行顺延——为最小改动，直接在现有 Grid 顶部加一行并给后续行调整 Row 号；或者保留 PicRoot 编辑并仅加 DataRoot 行。本计划采用：Grid 加一行 DataRoot，PicRoot 保留在下方，Row 号整体 +1）

- [ ] **Step 5: 删除旧四页**：ScanPage/CleanPage/PromotePage/DedupPage（.xaml/.xaml.cs）与 ScanViewModel/CleanViewModel/PromoteViewModel/DedupViewModel

- [ ] **Step 6: 构建 + 全页冒烟**

Run: VS MSBuild → 启动 exe 6 秒 → 进程存活
Expected: 构建 0 错误；进程 ALIVE

---

### Task 9: 真实数据只读验证 + 文档更新

**Files:**
- Modify: `PLAN.md`（阶段状态 + 验证记录）
- Modify: `AGENTS.md`（目录结构/UI 说明更新）

- [ ] **Step 1: 首页扫描只读验证（UIA）**

启动 GUI → 导航首页 → 点"扫描 Pic" → 右侧信息栏显示 Pic 已扫描（49 月、文件数）
预期：data_sources 表写入 pic 行；数字与基准一致（约 540,9xx / 537,8xx）

- [ ] **Step 2: 更新 PLAN.md**

阶段 3 说明追加"数据库为中心重构"；目录结构 Views 更新为 首页/工作台/设置 + RightPanelControl；删除旧四页引用

- [ ] **Step 3: 更新 AGENTS.md**

目录结构同步；UI 说明：三栏布局、WorkflowService/ScanStateService 服务层新 API 表行

- [ ] **Step 4: 最终构建**

Run: VS MSBuild + 启动存活确认
Expected: 0 错误 0 警告
