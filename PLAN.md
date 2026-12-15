# QQDataOptimizer 开发计划

## 项目目标

QQ NT 版数据维护工具的 WinUI3 图形界面版（C# 完全重写，无 Python 依赖）。
将已验证的 Python 版工具（旧版项目中的 `QQPic_ThumbCleanup.py`，不在本仓库）的全部功能并入 GUI：
扫描、清理（回收站/永久删除）、promote 提升、dedup 去重（SQLite 增量哈希 + NTFS 硬链接）。

## 架构决策

| 决策 | 选择 | 原因 |
|---|---|---|
| 后端 | C# 完全重写 | 最终零依赖单 exe，不依赖 Python 环境 |
| UI 框架 | WinUI3（WindowsAppSDK 1.7.250606001） | 用户指定 |
| 目标框架 | net9.0-windows10.0.19041.0 | 本机 SDK 9.0/10.0 |
| 打包 | `WindowsPackageType=None` + `WindowsAppSDKSelfContained=true` | 免打包、自包含，目标机器零依赖 |
| SQLite | Microsoft.Data.Sqlite 9.0.0 | 与 Python 版 hash_cache 表结构兼容，可复用 Python 建的数据库 |
| MVVM | 手写 INotifyPropertyChanged（零第三方 UI 依赖） | 避免额外依赖 |
| 目录结构 | 仓库根即项目目录，文档随源码入库 | 本地外层目录仅放本机快捷方式，方便启动；源码、文档、设计与截图统一由仓库根管理 |

## 目录结构

本地工作区中外层目录只为方便启动（快捷方式指向构建产物）；Git 跟踪范围以仓库根（即本地 `src\QQDataOptimizer\`）为准，文档与源码一起版本管理。

```
本地父目录\
├── QQDataOptimizer.lnk            ← 本机快捷方式（不入库）
└── src\QQDataOptimizer\           ← Git 仓库根
    ├── .gitignore
    ├── AGENTS.md / PLAN.md        ← 开发上下文与本文档
    ├── docs\                      ← 使用说明、设计与截图
    ├── QQDataOptimizer.csproj
    ├── App.xaml / App.xaml.cs     ← 应用入口
    ├── MainWindow.xaml / .cs      ← 单页工作台外壳（品牌栏 + Frame）
    ├── app.manifest               ← DPI PerMonitorV2
    ├── Services\                  ← 核心逻辑（阶段 2 已完成并验证）
    │   ├── Constants.cs           ← 匹配正则/扩展名集合
    │   ├── PicScanner.cs          ← 月份发现/扫描分类
    │   ├── ScanStateService.cs    ← 扫描快照 + data_sources 落库（阶段 3.5）
    │   ├── WorkflowService.cs     ← 一键编排 清理→提升→去重（阶段 3.5）
    │   ├── HashCacheDb.cs         ← SQLite 哈希缓存 + ops_log + data_sources
    │   ├── RecycleBinService.cs   ← SHFileOperationW 批量回收站
    │   ├── CleanService.cs        ← 清理循环+复核
    │   ├── PromoteService.cs      ← 提升+复核
    │   ├── DedupService.cs        ← 增量哈希/分组/硬链接/复核
    │   ├── Settings.cs            ← 配置持久化（%LOCALAPPDATA%\QQDataOptimizer，含 DataRoot）
    │   └── ProgressInfo.cs        ← 进度报告类型
    ├── Views\                     ← 单页工作台（WorkbenchPage / WorkbenchViewModel）
    ├── Controls\                  ← TaskProgressControl + RightPanelControl
    └── Common\                    ← MVVM 基类 + AppState（含 StateChanged 事件）+ UiFormat
```

## 阶段状态

| 阶段 | 内容 | 状态 |
|---|---|---|
| 1 | 脚手架 + WinUI3 构建链验证 | ✅ 完成（exe 可运行） |
| 2 | 服务层全链路（扫描/回收站/promote/dedup/缓存） | ✅ 完成（数字与 Python 版一致，见下） |
| 3 | UI 六页：总览/扫描/清理/提升/去重/设置 | ✅ 完成（NavigationView 导航 + 全页冒烟通过） |
| 3.5 | 数据库为中心 UI 重构（首页/工作台/右栏） | ✅ 完成（见下节） |
| 4 | GUI 联调验证（真实数据只读对照） | ✅ 完成（UIA 驱动 GUI 实测，数字与基准一致） |
| 5 | 自包含发布 + README | ✅ 完成（2026-12-16）：README 精简；GitHub Release `v0.1.2` 提供 win-x64 单文件自包含 `QQDataOptimizer.exe`（压缩后约 69 MB） |
| 6 | 日志、首次使用引导与首次扫描响应性修复 | ✅ 完成（2026-12-15）：持久化日志/性能记录；开始页三步引导与数据源卡片；优化页编号步骤与影响摘要；扫描全程后台 + 进度生命周期修复 |
| 6.1 | 最优画质选档修正 | ✅ 完成（2026-12-15）：真实数据 `_720` 分辨率/像素面积均高于 `_0`；promote 改为按实际像素面积选最高画质，旧顺序 `0,720,198` 自动迁移为 `720,0,198` |
| 6.2 | WinUI 界面继续打磨 | ✅ 完成（2026-12-15）：主题字典与品牌渐变、顶部品牌导航、1080×700 自适应居中窗口、开始页 Hero/三步引导/指标卡、优化页双栏步骤与确认/安全提示、渐变进度条与右栏固定日志入口；Light/Dark 双主题截图确认 |
| 6.3 | 扫描并入优化页（单页工作台） | ✅ 完成（2026-12-15）：删除开始页，第 0 步扫描/数据位置/源统计与步骤 1/2/3 同页；未扫描时锁定操作并显示「先扫描」；动态引导 Hero 随状态告诉下一步；按钮无障碍名称补齐；UIA 合成数据全流程通过 |
| 6.4 | 二次处理确认与重新扫描高亮 | ✅ 完成（2026-12-15）：`ProcessingStateService` 依据最新扫描 + ops_log 判断三类处理完成度；有优化历史时开始执行先弹 ContentDialog（默认取消）；三种处理均成功完成后高亮「重新扫描」、弱化执行按钮，重新扫描后复位；Step0 显示扫描后处理进度 chip；UIA 合成数据全流程验证 |
| 6.5 | 文件类型多选、显著日志与后台停止 | ✅ 完成（2026-12-15）：图片/表情/视频可多选且与「全部」自动联动；仅图片可用清理/补回；运行日志字号 14、任务开始自动展开，进度合并刷新；扫描/优化在独立 LongRunning 后台线程执行，新增红色「停止」按钮，Dedup 收集/分组/缓存修剪补齐取消检查；合成三类型数据 3 组硬链接与 7000 文件中途停止均验证 |
| 6.6 | 已完成操作变灰与最近操作详情 | ✅ 完成（2026-12-15）：最新扫描后已完成的清理/补回/去重操作复选框变灰（0.45）并显示“已完成·仍可选择”，实际仍可勾选；三类全完成时重扫高亮/执行变灰、扫描后复位；扫描也写入独立 ops_log 且不计入优化历史；最近操作显示最近10条，按扫描、清理、补回、去重分开展示标题与明细；UIA 临时DB验证全完成/部分完成/扫描后复位 |
| 6.7 | 文件类型复选框按已完成状态变灰 | ✅ 完成（2026-12-15）：ProcessingState 新增图片/表情/视频本扫描后已处理标记（清理/补回→图片；去重按 all/ori/emoji/video 组合范围）；四个类型复选框绑定 0.45 透明度与 HelpText 但仍可选，增加说明文案；十五项单测通过，复制DB验证仅去重 all 时三类全灰、全完成状态正确 |
| 6.8 | 空间占用汇报 | ✅ 完成（2026-12-15）：CleanResult.DeletedBytes / PromoteResult.CopiedBytes / DedupResult.LinkedBytes 统计实际字节；摘要卡新增 30px 大数字“去重累计节省空间”卡片，分项显示回收站待释放、永久删除、复制新增占用、新硬链接释放与本次净减少；合成数据验证数值与 UI，Release 构建通过 |
| 6.9 | 最近操作写入空间明细 | ✅ 完成（2026-12-15）：WorkflowService 的三类 LogOps detail 追加文件大小/新增占用/本次新释放/累计节省（回收站标注清空后可释放）；右侧最近操作随原始 detail 直接显示；合成数据 UIA 确认三项明细包含空间数字 |
| 6.10 | 仓库结构归档 | ✅ 完成（2026-12-16）：本地工作区将 Git 仓库根设在 `src\QQDataOptimizer\`，AGENTS.md、PLAN.md、docs 收入仓库根；外层仅保留启动快捷方式；GitHub 远端覆盖推送 |
| 6.11 | README 与公开仓库整理 | ✅ 完成（2026-12-16）：新增仓库根 README；文档与本机路径脱敏，仅保留不含个人信息的截图；重建单一根提交、清理旧历史并公开仓库 |

## 阶段 3.5 UI 重构说明（数据库为中心）

- **布局**：窗口 960×600 三栏（左导航 160 / 中央 Frame / 右栏 230）；导航 3 项：首页/工作台/设置（删除扫描/清理/提升/去重四页）
- **首页**：数据根目录（nt_data，Emoji/Video 预留）+ DB 信息（哈希缓存/操作历史/大小）+ 扫描按钮 + CSV 导出 + "先扫描"提示
- **工作台**：一键执行 清理→提升→去重（复选框选项 + 内联参数；去重不再单独确认，随整体执行；执行前自动刷新扫描快照）
- **右侧信息栏**（RightPanelControl 常驻）：数据源/数据库/扫描状态/空间/最近操作 + 快捷"重新扫描"
- **数据库**：新增 `data_sources` 表（scope/root/scanned_at/files/size）；`hash_cache`/`ops_log` 沿用
- **新服务**：`ScanStateService`（扫描快照落库；ScanAllSourcesAsync 全源扫描 Pic+Video+Emoji 统计，FileSystemEnumerable 秒级）、`WorkflowService`（一键编排，纯 .NET 可测，svc-test 验证通过：清理删 1/提升 2/去重链接 2/复核全 OK）
- **Emoji/Video 纳入**（阶段 3.6）：范围选择 Emoji/Video/全部 → 仅去重（DedupService.ResolveScope 已支持，后端零改动）；真实只读对照：Video 7,209 组/9,433 副本/4.2GB、Emoji 33,887 组/115,700 副本/42.5GB；修复 DedupService md5Map 并发写 bug（Dictionary→ConcurrentDictionary，Emoji 16 万文件首次扫描触发）
- **Settings**：新增 `DataRoot`（旧 PicRoot 兼容推导）

## 阶段 3 实现说明

- `Common\`：ObservableObject / RelayCommand / AsyncRelayCommand（执行期间自动禁用）/ TaskViewModelBase（日志+进度事件、取消令牌）/ AppState（全局 Settings + 窗口句柄）/ UiFormat
- `Controls\TaskProgressControl`：进度条 + 状态文本 + 只读日志框（DispatcherQueue 跨线程安全）
- 六页均为 Page + 独立 VM（x:Bind Mode=OneWay，DataTemplate 用 x:DataType）
- 操作历史：HashCacheDb 增量增加 ops_log 表（与 Python 版结构一致）+ LogOps/LoadOps
- 去重页两阶段（扫描→报告→执行→复核），scope 支持 ori/emoji/video/all/自定义目录
- **构建方式实测变更**：dotnet CLI 走 XamlCompiler.exe 路径静默失败（退出码 1 无输出）；
  必须用 VS MSBuild（MSBuildRuntimeType=Full → 内嵌 task 正常）。见 AGENTS.md

## UI 六页设计

| 页面 | 内容 |
|---|---|
| 总览 | Pic 根目录选择（FolderPicker）、磁盘空间、配置摘要、操作历史（ops_log） |
| 扫描 | 月份输入（留空=全部，或 2025-11,2026-01）、扫描按钮、分月统计表（ListView）、合计、导出 CSV |
| 清理 | 模式（回收站/永久）、月份、执行（扫描→清单→删除→复核）、进度+日志+取消 |
| 提升 | 选档顺序（0,720,198）、复制/移动切换、月份、执行+进度+复核 |
| 去重 | scope（ori/emoji/video/all/自定义）、min-size/threads、报告↔执行、两阶段进度、缓存命中信息 |
| 设置 | 各默认值编辑保存、数据库路径显示 |

## 验证记录（基准数字，阶段 4 对照用）

真实数据（`<QQ数据根目录>\nt_qq\nt_data\Pic`）：
- 月份数：49（2022-02 ~ 2026-08）
- Ori 文件 540,926 个 / 基名 537,855（C# 实测）
- dedup：42,129 组 / 128,183 额外副本 / 可释放 **44.12 GB**（与 Python 版完全一致）
- 哈希缓存复用：540,929 命中 + 13 增量（复用 Python 建的 `qq-pic-thumb-cleanup\QQPic_ThumbCleanup.db`）
- Thumb 已于此前清理完毕（现仅剩零星 QQ 新写入文件）
- 测试目录全链路：promote 2 成功、recycle 7 删除 0 失败、dedup 链接 1 复核 nlink>1=2 全部通过

### 阶段 4 实测（2026-08-03，全程只读，未执行任何删除/提升/链接）

服务层（svc-verify 控制台，真实数据只读 + 参考 DB 副本）：
- 月份 49 ✅；Ori 文件 540,958 / 基名 537,873（较基准 +32/+18，QQ 持续新写入）
- dedup（min 4096, 8 线程, DB 副本）：42,130 组 / 128,185 副本 / 44.12 GB / 缓存命中 540,942 + 新哈希 17 ✅
- 只读确认：首月 Ori 无 .qqdedup.tmp 残留

GUI（UIA 自动驱动真实点击，进程内验证）：
- 总览页：磁盘空间（NTFS 可用 139.59 GB / 共 931.51 GB）、配置摘要、ops_log 操作历史 50 条正常
- 扫描页：49 行分月表格 + 合计行（基名 537,875 / Thumb 110 / Safe 65 / Keep 45 / 17.53 MB / 15.60 MB）+ 进度"49/49 100%" ✅
- 去重页：仅点击"扫描"（未点"执行硬链接"），报告 42,130 组 / 128,185 副本 / 44.12 GB / 命中 540,959 + 新 2 ✅
- 差异全部来自 QQ 持续新写入文件，可解释；GUI 与服务层数字一致

## 风险与已解决问题

- ✅ WindowsAppSDK PRI 任务缺失（MSB4062）：装 VS UWP workload + csproj 中 `AppxMSBuildToolsPath` 指向 VS 2022 AppxPackage 目录（dotnet CLI 默认找不到）
- ✅ `File.CreateHardLink` 在非 windows TFM 不可用：改为 P/Invoke `CreateHardLinkW`
- ✅ `FileInfo.LinkCount` 不存在：P/Invoke `GetFileInformationByHandle` 的 NumberOfLinks / 文件 ID（卷序列号+文件索引）判断 samefile
- ⚠️ `.qqdedup.tmp` 临时文件：中断时可能残留（rename→link→delete 安全流程，仅中断窗口期）
