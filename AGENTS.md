# AGENTS.md — QQDataOptimizer 开发上下文

给后续开发 agent 的环境、命令、架构与验证基准。

## 仓库位置

- 本地工作区的 Git 仓库根为 `src\QQDataOptimizer\`（即项目根）；`AGENTS.md`、`PLAN.md`、`docs\` 均位于仓库根内，随源码一起版本管理。
- 外层 `QQDataOptimizer\` 目录仅保留 `src\` 与本机快捷方式 `QQDataOptimizer.lnk`，方便启动，不属于仓库内容。

## 项目简介

QQ NT 版数据维护工具 WinUI3 GUI（C# 全重写）。功能：扫描、清理（回收站/永久）、promote 提升、dedup 去重（SQLite 增量哈希 + NTFS 硬链接）。
Python 参考实现：旧版项目中的 `QQPic_ThumbCleanup.py`（不在本仓库；逻辑已验证，C# 版与之数字一致）。

## 环境

- 本机：Windows 10 Pro 22H2，NTFS
- .NET SDK 9.0.310 与 10.0.102（构建用 9.0）
- Visual Studio 2022 Community 17.14.25，已装"通用 Windows 平台开发"工作负载
- 无需 Python（GUI 版不依赖；旧脚本版仍可用）
- **构建约束**：WindowsAppSDK 的 PRI 任务在 VS 的 AppxPackage 目录；csproj 已通过 `AppxMSBuildToolsPath` 属性显式指向
  `C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Microsoft\VisualStudio\v17.0\AppxPackage\`
  （换机器需同步修改；或改用 VS MSBuild：`& "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe"`）

## 构建与运行

```powershell
# 构建（x64）——必须用 VS MSBuild（Full runtime）：
# dotnet CLI（Core runtime）会走 XamlCompiler.exe 路径，静默失败（退出码 1 无输出）
& "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe" ".\QQDataOptimizer.csproj" /p:Platform=x64 /m /v:m

# 运行（自包含，免装 runtime）
".\bin\x64\Debug\net9.0-windows10.0.19041.0\QQDataOptimizer.exe"

# 单文件自包含发布（win-x64）：输出单个 QQDataOptimizer.exe
# 若之前做过目录发布，先删除 bin\obj 下的 Release 目录，避免复用不含重定向的旧清单
& "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe" ".\QQDataOptimizer.csproj" /restore /p:Platform=x64 /p:Configuration=Release /p:RuntimeIdentifier=win-x64 /p:SelfContained=true /p:PublishSingleFile=true /p:EnableCompressionInSingleFile=true /p:IncludeAllContentForSelfExtract=true /p:EnableMsixTooling=true /p:DebugType=None /p:DebugSymbols=false /p:PublishDir=... /t:Publish
```

## 代码规范

- 无第三方 UI/框架依赖：MVVM 基类手写（INotifyPropertyChanged + RelayCommand），放 `Common\`
- XAML 绑定用 x:Bind（编译期绑定），Mode=OneWay
- 服务层（Services\）不引用 WinUI：纯 .NET，可在控制台项目引用测试（见下）
- 进度上报：`IProgress<ProgressInfo>`（Stage/Done/Total/Extra）；取消：`CancellationToken`
- 长任务必须支持取消按钮（GUI 要求）
- 中文注释与 UI 文案

## 服务层 API（阶段 2 已完成，勿改动已验证逻辑）

| 类型 | 关键成员 | 说明 |
|---|---|---|
| `Constants` | SuffixRegex、KnownExts、GetBaseName | 匹配规则与 Python 版一致（正则 `_(\d+)\.(png\|jpg\|jpeg\|gif\|webp\|bmp\|suf)$` IgnoreCase） |
| `PicScanner` | ListMonths(root, only)、ScanMonth(root, month) → MonthScanResult | 分类：Safe（有 Ori）/ Keep（无 Ori）+ KeepVariants（base→variant→FileEntry） |
| `ScanStateService` | ScanAllAsync(picRoot, only, dbPath, progress, ct) → List\<MonthScanResult\> | 扫描快照 + 更新 data_sources（阶段 3.5 新增） |
| `WorkflowService` | ExecuteAsync(picRoot, dbPath, doClean/doPromote/doDedup, CleanOptions/PromoteOptions/DedupOptions, progress, ct) | 一键编排 扫描→清理→提升→去重；单阶段失败不阻断（阶段 3.5 新增） |
| `HashCacheDb` | 构造(dbPath, rebuild)、LoadAll、UpdateBatch、UpdateMtime、LogOps、LoadOps、UpsertDataSource、LoadDataSources、GetStats | 表：hash_cache（Python 兼容）/ ops_log / data_sources |
| `RecycleBinService` | SendToRecycleBin(paths) → int | SHFileOperationW，FO_DELETE+FOF_ALLOWUNDO 批量 |
| `CleanService` | RecycleAsync/DeleteAsync/VerifyRemaining | 批失败降级逐文件；复核 Thumb 剩余==Keep 数 |
| `PromoteService` | PromoteAsync(results, order, useMove)、Verify | 优先按档位图片实际像素面积选最高画质（同面积取更大文件）；尺寸不可读才按 order 回退；默认顺序 `720,0,198`；目标已存在跳过；复制默认 |
| `DedupService` | ResolveScope、ScanAsync（返回 DedupReport+GroupList）、ExecuteAsync、Verify | 增量哈希（mtime 容差 1e-6）；硬链接安全流程 Move→CreateHardLinkW→Delete，失败回滚；文件 ID 判断已链接 |

关键行为（与 Python 版一致，改动需对照验证）：
- Promote 画质选择：档位 `_720`（实测 1080–1280px 级）> `_0`（648px 级）> `_198`（198px 级）；旧默认顺序 `0,720,198` 已废弃，加载时自动迁移为 `720,0,198`；`ChooseVariantKey` 以实际像素面积优先，不只看后缀/文件字节数
- 主副本 = 组内 LastWriteTimeUtc 最早
- 硬链接后更新缓存 mtime（=主副本 mtime），避免下次重哈希
- 幂等：已链接文件（文件 ID 相同）自动跳过
- CreateHardLinkW 返回 FALSE 不抛异常：必须检查返回值并回滚 tmp（否则唯一副本被误删）

## 数据与配置路径

- QQ 数据：`<QQ数据根目录>\nt_qq\nt_data`（DataRoot）
  - `Pic`：54 万 Ori，49 个月 Ori/Thumb（清理/提升/去重）
  - `Video`：`YYYY-MM\Ori\md5.mp4 + Thumb\md5_0.png`（与 Pic 同构，约 8 万文件）→ **仅去重**（实测 7,209 组 / 9,433 副本 / 4.2 GB）；md5 内容寻址命名
  - `Emoji\emoji-recv`：43 个月 `Ori\md5.jpg`（16.6 万文件，跨月重复 103,235 份）→ **仅去重**（实测 33,887 组 / 115,700 副本 / 42.5 GB）；personal_emoji（947 Ori/863 Thumb）/ marketface 图标等不动
- 应用配置：`%LOCALAPPDATA%\QQDataOptimizer\settings.json`（含 DataRoot/PicRoot 兼容字段）；数据库默认同目录 `QQDataOptimizer.db`
- 参考数据库（Python 版建的，可复用/对照）：`<旧版项目目录>\QQPic_ThumbCleanup.db`（约 207 MB，540,929 条哈希）

## 日志与体验改动（2026-12-15）

- 持久化日志：`Services\AppLog.cs`，写 `%LOCALAPPDATA%\QQDataOptimizer\logs\qqdo-yyyyMMdd.log`，按天、保留 14 天、逐行追加关闭，运行中可直接打开；记录启动/异常/扫描/工作流/去重各阶段耗时与错误。UI 入口：右栏底部固定「打开日志文件夹」及工作台右栏「高级选项与诊断」里的日志/CSV。详见 `docs\logging-and-usage.md`。
- **单页工作台**：原 OverviewPage/OverviewViewModel 已删除；数据位置、扫描、对象、操作、确认、进度、DB、日志、CSV 全部在 `Views\WorkbenchPage` + `Views\WorkbenchViewModel`。第 0 步扫描完成后，步骤 1/2/3 的选项才解锁；`扫描 → 选对象 → 选操作 → 执行` 都在同一页。
- 首次扫描修复：扫描/工作流整体在后台线程，服务层 `ConfigureAwait(false)`；`ProgressInfo` 增加 `ProgressState`，只有最终成功才 `Completed`，运行中进度条最高 99%；TaskProgressControl 日志最多 200 行；同一时刻只允许一个长任务。
- 优化安全默认：默认仅勾选「合并重复文件（硬链接）」；清理/补回默认关闭，仅表情/视频时清理/补回自动取消并置灰；月份筛选、重建缓存、DB、诊断日志收进右栏「高级选项与诊断」。
- 最优画质修正：新增 `Services/ImageHeader.cs`（头部读取 PNG/JPEG/GIF/BMP/WebP 尺寸）；promote 选档按像素面积优先；Settings 旧默认顺序 `0,720,198` 自动迁移为 `720,0,198`；默认只看无损去重仍可勾选清理/补回。

## UI 说明（2026-12-15 单页工作台）

- 窗口：启动按 DIP 设 1080×700，并按工作区等比缩小后居中；内容区可滚动。内宽 <980 时右侧状态栏自动收起（MainWindow.ContentHost_SizeChanged），恢复宽度后重新显示。
- 外壳：无 NavigationView / 无页面标签；MainWindow 顶部自绘品牌栏（渐变图标 +「QQ 数据优化」+ 右侧「本地处理 · 只读扫描 · 一页完成」），ContentHost 内是单 Frame（WorkbenchPage）+ 320px 右侧状态栏。
- 主题：`App.xaml` 定义 Light / Dark / HighContrast ThemeDictionaries；`AppBackgroundBrush` 主题渐变、`HeroGradientBrush` 品牌头图、卡片/图标块/步骤徽章/语义色。页面 `EntranceThemeTransition` 入场，Hero 用 `ThemeShadow`。
- 动态引导 Hero：`WorkbenchViewModel.GuideStepLabel / GuideTitle / GuideText` 依据当前状态实时变化（读取中 / 未扫描 / 扫描中 / 扫描失败 / 待选操作 / 可执行 / 优化中 / 成功 / 失败 / 取消），始终告诉用户下一步做什么；范围是 Emoji/Video 时提示只支持合并重复文件。
- 第 0 步「扫描数据」：编号 0 徽章、扫描状态 chip、渐变扫描/重新扫描按钮（运行中变取消按钮并显示）、数据文件夹 TextBox + 选择文件夹、目录 hint 或 InfoBar 警告、三枚紧凑源统计 chip（图片/视频/表情）。
- 锁步引导：`CanEditOptions = !IsBusy && _stateLoaded && IsScanned`；未扫描时步骤 1/2 的多选复选框、操作项和「开始执行」禁用并显示「先扫描」锁徽章；扫描状态来自 `data_sources` 且校验 root 路径，不一致时按未扫描处理。
- 步骤 1/2：左列两个编号卡片——①「要处理什么？」图片/表情/视频三个可多选复选框，三者全选自动勾选「全部」，勾选/取消「全部」联动三者；当前范围说明动态变化，Emoji/Video 不提供清理/补回；②「要做什么？」三项 Inset 选项（清理多余缩略图 / 补回缺失原图 / 合并重复文件，白话解释），选图时清理/补回可用，仅表情/视频时自动禁用并取消。
- 右列：顶部是「运行进度」TaskProgressControl（状态图标 + 渐变进度条 + 可展开的「运行日志」，日志字号 14、默认在任务开始时展开，状态行右侧有红色边框「停止」按钮）；其下是 Summary 确认卡（3·确认并开始、PlanSummary、HasResult 时结果卡置于按钮上方、SafetyNote、主按钮），底部「高级选项与诊断」折叠月份筛选/重建缓存/DB 路径/日志/CSV。
- 右侧 `RightPanelControl`：最近扫描大号时间、3 类源数量图标卡、磁盘可用、最近 10 条操作（扫描与每项处理分开，带标题、结果明细与时间）；「打开日志文件夹」固定底部；未扫描提示「点击下方「重新扫描」开始」。
- 右侧快捷：`RightPanel_RefreshRequested` → `WorkbenchPage.RequestScan()` 滚回顶部并扫描；若有任务正在运行只提示不并发。同一时刻只允许一个长任务（TaskViewModelBase 全局保护）。
- 可访问性：富内容按钮（扫描、执行、选择文件夹、重新扫描、打开日志）都设置 `AutomationProperties.Name`；`ScanButton/ExecuteButton/RescanButton` 等 x:Name 作为稳定的自动化标识。
- 文档：日志/画质/UI 操作说明见 `docs/logging-and-usage.md`。

## 2026-12-15 追加：二次处理确认与重新扫描高亮

- `Services/ProcessingStateService.cs`：读取 `data_sources` 的有效最新扫描时间 + `ops_log`（尾部 500 条）中 **在该扫描之后**、失败数为 0 的清理（`回收站`/`永久删除`）、`promote`、`dedup` 记录，得到三项目标完成状态（`CleanDoneAfterScan` / `PromoteDoneAfterScan` / `DedupDoneAfterScan`）；`AllThreeDone` 表示三种操作均已有成功记录。
- 执行前确认：`WorkbenchViewModel.ConfirmReoptimizationIfNeededAsync` 在每次点击「开始执行」时从 DB 重新读取 `ProcessingState`；只要 `ops_log` 有任何历史（`HasHistory`），就通过 `ConfirmationRequested` 让页面弹出 `ContentDialog`，文案说明最近优化时间/动作、最近扫描后完成了哪些、尚缺哪些，以及本次计划；主按钮「仍要继续」，关闭按钮「取消」且为默认按钮。取消不会改动文件、不会启动任务，只写「已取消本次执行」日志。无历史时直接执行。
- 重新扫描高亮：`AllThreeProcessed` 为真时，Step0 的「重新扫描」用 `PrimaryButtonStyle` 高亮、`开始执行` 降为默认样式；未完成时相反（扫描按钮为次要，执行按钮高亮）。未扫描/扫描中仍高亮扫描按钮。`ScanButtonHelpText` / `ExecuteButtonHelpText` 同步反映状态（UIA 可读）。
- 进度提示：Step0 状态 chip 旁显示 `ProcessingProgressText`：「本次扫描后：清理✓ · 补回– · 去重✓」或「三种处理均已完成」；动态 Hero 在三种完成后变为「三种处理均已完成，建议重新扫描」，提示点击高亮的重新扫描；如再次执行会先弹确认。手动重新扫描成功后会刷新 `data_sources.scanned_at`，三种完成状态清零、扫描按钮恢复次要、执行按钮恢复主要。
- 状态来源边界：该完成判断是“当前扫描后三种操作均成功记录”，不是逐文件完成表；`ops_log` 的失败数>0 不计为完成。`ExecuteAsync` 结束后会 `RefreshAll()` 重算状态；二次确认期间 `_isAwaitingConfirmation` 会禁用执行按钮避免重复弹窗。

## 2026-12-15 追加：文件类型多选、运行日志与后台停止

- 文件类型改为**多选**：`ProcessImages / ProcessEmoji / ProcessVideo` 三个布尔量；`ProcessAll = 三者皆选`，勾选或取消「全部」会同步选中/取消三者。任意组合都可执行：图片参与时清理/补回可用；仅表情、仅视频或两者组合只允许合并重复文件。`DedupOptions.Scope` 可为 `ori` / `emoji` / `video` / `all` 或逗号组合（如 `ori,emoji`）。
- 扫描与优化使用 `Task.Factory.StartNew(..., TaskCreationOptions.LongRunning)` 的独立后台线程承载整段异步工作；UI 线程不参与文件遍历/哈希/链接。`TaskProgressControl` 对高频进度采用「只保留最新一条、合并一次 Dispatcher 回调」策略，避免大批量文件时进度事件灌满 UI 队列。
- 「运行日志」字号 14、默认高度 176，任务开始时自动展开；运行状态旁显示「停止」按钮（仅 IsBusy 时可见），点击后写 `已请求停止当前任务…` 并触发统一取消令牌。DedupService 的目录收集、缓存比对、分组及 WorkflowService 的缓存修剪循环都增加了 `ct.ThrowIfCancellationRequested()` 检查，停止一般在一两个检查点内完成。
- 取消扫描与取消执行分别显示「扫描已取消」/「本次执行已取消」，不把取消误报为失败；已完成的阶段结果保留。

## 2026-12-15 追加：已完成操作变灰与最近操作详情

- **最新扫描后的已完成操作**：`WorkbenchViewModel` 暴露 `IsCleanDoneAfterScan / IsPromoteDoneAfterScan / IsDedupDoneAfterScan`、对应 `*OptionOpacity`（完成时 0.45，否则 1.0）与 `*OptionHelpText`；操作复选框仍保持 `IsEnabled`（可以再次选择），但视觉变灰，并在下方显示「本次扫描后已完成 · 仍可选择」。全部完成时 `AllThreeProcessed=true`：重新扫描主按钮、开始执行降为次要；重新扫描成功后三项完成标记归零、复选框恢复正常、开始执行恢复主按钮。
- **扫描也记为操作**：`ScanAsync` 成功后会在后台写一条 `ops_log(action="扫描", mode="", detail=OpsSummary.BuildScanDetail(...))`，detail 含图片/视频/表情数量、总文件数与总大小（如 `图片 593,625 个 / 视频 92,733 个 / 表情 6,724 个 · 共 693,082 个文件 / 209.48 GB`）。`ProcessingStateService` 统计优化历史/最近优化动作时只认清理/补回/去重动作，**忽略扫描记录**，因此首次扫描不会误触发二次确认。
- **文件类型复选框的已完成变灰**：`ProcessingState` 新增 `ImageProcessedAfterScan / EmojiProcessedAfterScan / VideoProcessedAfterScan`。判定：本次扫描之后成功的清理或补回 → 图片；成功的去重按 `mode` 范围覆盖（`all` → 图片+表情+视频；`ori` → 图片；`emoji` → 表情；`video` → 视频；逗号组合按并集；旧空范围按图片；失败/扫描前记录不计）。`WorkbenchViewModel` 暴露 `IsImageProcessedAfterScan` 等、`*TypeOpacity`（已处理 0.45，否则 1.0）及 HelpText；图片/表情/视频与「全部」复选框均绑定，仍保持 `IsEnabled`；下方显示「变灰的类型已在本次扫描后处理过，仍可选择；未变灰的尚未处理。」。`AllThreeProcessed` 仍只看三类处理操作全部成功。
- **最近操作更详尽**：右侧栏读取最近 40 条 ops，按动作格式化标题与明细后显示最近 10 条（每条 13px 标题 + 12px 明细 + 时间）；清理显示方式与月份、补回显示复制/移动、去重显示范围（全部类型/图片、表情、视频组合），各类型处理独立成条。旧版数据库若最新扫描没有对应 `扫描` 记录，会用 `data_sources` 合成一条“扫描数据 · 更新数据库索引”用于展示，不写回数据库。

## 2026-12-15 追加：空间占用汇报

- 服务结果增加字节指标：`CleanResult.DeletedBytes`（回收/永久删除成功文件的大小）、`PromoteResult.CopiedBytes`（仅复制模式的新增占用）、`DedupResult.LinkedBytes`（本次新建硬链接实际释放的副本大小）；`DedupReport.DupBytes` 仍是全部重复组的累计可节省空间。
- `WorkbenchViewModel.ApplySpaceReport` 在每次执行返回后生成 `HasSpaceReport / SpaceHeadlineAmount / SpaceHeadlineLabel / SpaceHeadlineDetail / SpaceBreakdown / SpaceNetText`；在摘要卡中新增带强调色边框的「空间占用汇报」大字号卡片（金额 30px）：有去重时大数字为“去重累计节省空间”，并列出清理（移入回收站待释放 / 永久删除已释放）、补回（复制新增占用 / 移动不新增）与去重的本次明细；净减少 = 永久删除字节 + 新硬链接释放字节 − 复制新增占用，回收站部分单独标注“清空后可再释放”。扫描/开始新任务时清空上一份汇报。
- 说明：回收站中的文件尚未释放磁盘，不纳入“本次实际净减少”；“去重累计节省”是当前全部重复组只保留一份物理数据的节省，不等于本次新释放（后者是 `LinkedBytes`）。
- 空间明细也写入 ops_log：清理为 `… · 移入回收站 X（清空后可释放）` 或 `… · 已永久删除 X`；补回为 `… · 复制新增占用 X` 或 `… · 移动未新增占用`；去重为 `… · 本次新释放 X · 累计节省 Y`。右侧「最近操作」直接显示这些附加明细（旧记录无字节字段不会补写）。

## 验证基准（阶段 4 用）

真实数据对照数字（C# 与 Python 版一致）：
- 月份 49；Ori 文件 540,926 / 基名 537,855
- dedup：42,129 组 / 128,183 副本 / 44.12 GB
- 增量：缓存命中 540,929 / 新哈希 13
- Thumb 基本已清空（仅 QQ 新写入的零星文件）

服务层独立验证方法（不依赖 WinUI 构建）：
临时控制台项目 `%TEMP%\svc-test\svc-test.csproj`
（Compile Include 链接 Services\*.cs，可跑真实数据只读验证与测试目录全链路）。

## 注意事项

- `.qqdedup.tmp` 残留文件：中断窗口期产物，检查 `Ori\*.qqdedup.tmp`
- 硬链接特性：文件数不变、数据只存一份；QQ 无感知；备份工具可能复制多份
- 回收站方式：清空回收站前空间不释放；`SHFileOperationW` 批失败降级逐文件
- 不删：Ori、无原图对应的 Thumb、非图片文件（非 KnownExts）
- Thumb 档位画质（promote 选择依据）：`_720`≈1080–1280px 级、`_0`≈648px 级、`_198`≈198px 级，均非原图。旧默认顺序 `0,720,198` 会把 `_0` 排到 `_720` 前面，是错误的；现默认 `720,0,198`，且 `PromoteService` 会用实际像素面积兜底。注意真实 Thumb 里还有 `.jpg` 扩展名但内容实际是 PNG 的文件，必须按文件头判尺寸。
- Emoji 63.9 GB / Video 52.4 GB 目录：dedup scope 可扩展（ori/emoji/video/all），GUI 去重页已设计 scope 选择
