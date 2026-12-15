# QQDataOptimizer UI 重构设计：数据库为中心 + 首页/工作台/右侧信息栏

日期：2026-08-03
状态：已确认（用户逐节批准）

## 背景与目标

当前六页（总览/扫描/清理/提升/去重/设置）各自独立扫描、互不知晓状态。目标：
1. 整体逻辑围绕数据库（SQLite 为中枢：数据源状态、扫描快照、哈希缓存、操作历史）
2. 清理/提升/去重收敛为"一键优化"，三者只是执行选项
3. 首页 = 数据源 + DB 信息 + 扫描入口 + 门禁提示
4. 右侧信息栏全局常驻，回答"数据源/DB/扫描状态"三个问题
5. 窗口缩小为约 960×600

## 设计决策（用户确认）

| 决策 | 选择 |
|---|---|
| 布局 | 三栏：左导航 160px / 中央内容 / 右侧信息栏 ~230px 常驻 |
| 导航 | 3 项：首页 / 工作台 / 设置（删除 扫描/清理/提升/去重 四页） |
| 工作台形态 | 单面板"执行优化"：三操作复选框 + 参数内联，一键执行 |
| 执行顺序 | 固定 清理 → 提升 → 去重（对象不相交，无冲突；提升产物被本轮去重覆盖） |
| 去重 | 收敛为第三阶段直接执行（不再单独确认报告；哈希缓存增量保证幂等） |
| 快照策略 | 操作前自动刷新：每次执行前无条件重扫（实测 0.7s）保证最新；data_sources 仅作展示 |
| 数据源 | Settings 新增 DataRoot（nt_data 根）；PicRoot=DataRoot\Pic 派生；Emoji/Video 预留 |
| 窗口 | 约 960×600（AppWindow.Resize） |
| 门禁 | "先扫描才能操作"= data_sources 无记录时自动扫 + 首页显式扫描按钮 |

## 操作顺序分析（关键推理）

- 清理动 Safe Thumb（有 Ori）、提升动 KeepVariants Thumb（无 Ori）→ 写入 Ori、去重只动 Ori（内容哈希→硬链接）
- 三者操作对象两两不相交 → 无直接顺序依赖，可先后执行
- 真正的顺序问题来自"共享数据库快照 vs 操作改变文件系统" → 由"操作前自动重扫（0.7s）"解决
- 每次操作完成后置快照失效，下次操作自动重扫

## 数据库模型

现有表沿用：`hash_cache`（哈希缓存）、`ops_log`（操作历史）

新增表：

```sql
CREATE TABLE IF NOT EXISTS data_sources (
    scope      TEXT PRIMARY KEY,   -- 'pic' | 'emoji' | 'video'
    root       TEXT,
    scanned_at REAL,
    files      INTEGER,            -- 最近扫描文件数
    size       INTEGER             -- 最近扫描字节数
);
```

HashCacheDb 新增方法：
- `UpsertDataSource(scope, root, files, size)`（scanned_at=now）
- `LoadDataSources() → Dictionary<string, DataSourceRow>`
- `GetStats() → (HashCount, OpsCount)`（哈希条数/操作历史条数）
- DB 文件大小由调用方 `FileInfo` 读取

## 架构组件

### Services\（纯 .NET，可控制台测试，不引用 WinUI）

**WorkflowService**（新增，核心编排）：
```csharp
public record CleanOptions(bool Permanent, string Months, int BatchSize);
public record PromoteOptions(string Order, bool UseMove, string Months);
public record DedupOptions(string Scope, long MinSize, int Threads, bool Rebuild);

public static async Task<WorkflowResult> ExecuteAsync(
    string picRoot, string dbPath,
    bool doClean, bool doPromote, bool doDedup,
    CleanOptions? clean, PromoteOptions? promote, DedupOptions? dedup,
    IProgress<ProgressInfo> progress, CancellationToken ct)
```
流程：扫描快照（PicScanner 全量）→ [清理] Safe→Recycle/Delete → 复核 → LogOps → [提升] KeepVariants→Promote → 复核 → LogOps → [去重] ResolveScope+ScanAsync+ExecuteAsync → Verify → LogOps。
进度阶段：`scan` / `clean` / `promote` / `dedup`。
返回：各操作统计 + 复核汇总（WorkflowResult）。

**ScanStateService**（新增，快照与门禁）：
- `ScanAll(picRoot, monthsFilter, progress, ct) → List<MonthScanResult>`（内存快照 + 更新 data_sources）
- `EnsureFresh(db, picRoot, ...)`：**无论有无记录，操作前总是执行一次重扫**（0.7s 无感）并返回最新快照；data_sources 仅用于首页/右栏展示"是否扫描过"（门禁的提示语义），不参与执行判定
- 快照缓存于静态属性，操作完成后失效

### Views\（页面重组）

| 文件 | 说明 |
|---|---|
| `OverviewPage`（改） | 数据源卡片（DataRoot 选择 + Pic/Emoji/Video 状态）、DB 卡片（路径+统计）、扫描按钮+进度、CSV 导出、门禁提示 |
| `WorkbenchPage`（新） | 月份 + 三操作复选框 + 内联参数 + 执行/取消 + 进度 + 日志 + 结果区 |
| `SettingsPage`（改） | 保留，字段增加 DataRoot；删除其余不动 |
| `RightPanelControl`（新控件） | 右侧信息栏：数据源/数据库/扫描状态/空间/最近操作 + 快捷"重新扫描" |

删除：ScanPage、CleanPage、PromotePage、DedupPage 及对应 VM。

### 布局（MainWindow.xaml）

```
Grid 三列（160 / * / 230）
├─ 左：NavigationView（3 项：首页/工作台/设置）
├─ 中：Frame
└─ 右：RightPanelControl
```
窗口：构造中 `AppWindow.Resize(new SizeInt32(960, 600))`。

### 状态刷新联动

- `AppState.StateChanged`（静态事件）：首页扫描完成、工作台执行完成、右栏快捷扫描完成时触发
- RightPanel 订阅刷新；页面切换（Frame.Navigate）时也刷新

## Settings 迁移

- 新增 `DataRoot` 属性；`PicRoot` 保留（向后兼容）
- 解析：`DataRoot` 非空 → `PicRoot = DataRoot\Pic`；为空 → 尝试 `Path.GetDirectoryName(PicRoot)`（原 nt_data 推导）→ 仍空则提示设置
- 旧 settings.json 只有 PicRoot：首次运行自动把 `DataRoot = Path.GetDirectoryName(PicRoot)` 写回

## 错误处理

- 操作阶段各自 try/catch：单个阶段失败不阻断后续阶段（日志记录，继续下一阶段）
- 取消：CancellationToken 贯穿；任一阶段取消即中止剩余阶段
- 去重阶段失败清单记录进日志；复核差异记录但不上抛
- 数据库打开失败：首页显示错误，工作台禁止执行

## 测试

1. **svc-test（控制台）**：新增 WorkflowService 测试——测试目录构造 Safe+KeepVariants+重复内容，一键执行（清理+提升+去重），断言：Safe 被删、无 Ori 基名数下降、重复文件 nlink>1、复核通过、ops_log 三条记录
2. **GUI 冒烟**：构建 + 启动存活 + UIA 驱动：导航 3 页、首页点扫描（只读）、右栏状态刷新
3. **只读对照（svc-verify 或 GUI 首页扫描）**：真实数据 49 月数字一致（不执行任何写操作）

## 非目标（YAGNI）

- Emoji/Video 实际纳入扫描（仅 UI 预留"未纳入"状态行）
- 真正的并行执行（多任务并发）
- 扫描结果文件级持久化（快照只在内存 + data_sources 统计行）
