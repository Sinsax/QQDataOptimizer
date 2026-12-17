# QQDataOptimizer 开发计划

## 项目目标

QQ NT 本地数据维护工具：扫描、清理多余缩略图、补回缺失原图（promote）、合并重复文件（dedup，SQLite 增量哈希 + NTFS 硬链接）。

## 当前架构（2026-12-16 起）

| 决策 | 选择 | 原因 |
|---|---|---|
| 后端 | C# / .NET Framework 4.8 | Windows 10/11 自带运行时，无需安装 |
| UI | WPF 单页工作台 | 轻量桌面 GUI，不再受 WinUI 3 运行时体积拖累 |
| 数据库 | Microsoft.Data.Sqlite 9.0.0（netstandard2.0） | 兼容既有 `hash_cache` / `ops_log` / `data_sources` |
| 单文件分发 | Costura.Fody 6.2.0（`CreateTemporaryAssemblies=true`） | 约 1.4 MB 单个 EXE；内嵌 SQLite 原生库，首次启动临时解包 |
| 配置 | DataContractJsonSerializer | net48 无 System.Text.Json，字段与旧版 settings.json 一致 |
| 目录结构 | 仓库根即项目目录（本地 `src/QQDataOptimizer`） | 源码与文档统一版本管理；外层仅启动快捷方式 |

## 目录结构

本地工作区外层 `QQDataOptimizer` 仅放 `src` 与本机快捷方式；Git 仓库根为 `src/QQDataOptimizer`：

```
QQDataOptimizer/
├── QQDataOptimizer.csproj        WPF net48 项目；引用 Microsoft.Data.Sqlite、Costura.Fody
├── App.xaml / App.xaml.cs        入口、启动日志、全局异常钩子
├── MainWindow.xaml / .xaml.cs    单页 WPF 工作台：扫描/选项/进度/确认/侧栏/高级选项
├── app.manifest / FodyWeavers.xml(.xsd) / GlobalUsings.cs
├── Common/                        ObservableObject、RelayCommand、TaskViewModelBase、AppState、UiFormat、WpfConverters、IsExternalInit
├── Services/                      Constants、FastFileEnumerator、PicScanner、ScanStateService、HashCacheDb、CleanService、RecycleBinService、PromoteService、DedupService、ImageHeader、WorkflowService、ProcessingStateService、Settings、AppLog、OpsSummary、ProgressInfo、TextUtil
├── Views/WorkbenchViewModel.cs    单页工作台 ViewModel（可复用）
├── docs/                          使用说明与历史设计/计划文档
└── AGENTS.md / PLAN.md            开发上下文与本文档
```

## 阶段状态

| 阶段 | 内容 | 状态 |
|---|---|---|
| 1–4 | WinUI 3 脚手架、服务层（扫描/清理/补回/去重/缓存）与 GUI 联调 | ✅ 完成（历史，验证数字见下） |
| 5 | 自包含发布 + README | ✅ 完成（2026-12-16） |
| 6 | 日志、单页工作台、确认、多选类型、变灰、空间汇报等 | ✅ 完成（2026-12-15） |
| 6.10–6.11 | 仓库根迁移、文档脱敏、历史重建、README 与 Release 整理 | ✅ 完成（2026-12-16） |
| 7.0 | **WPF / .NET Framework 4.8 轻量化重写** | ✅ 完成（2026-12-16）：WinUI 3 单 EXE 165.8 MB（压缩后 68.7 MB）降至 WPF 单 EXE 1.42 MB |
| 7.1 | **WPF 界面打磨** | ✅ 完成（2026-12-17）：WindowChrome 一体化标题栏、两步并列 + 进度/确认并列的卡片布局、类型胶囊/操作卡片/分段单选、圆角按钮与输入框、自绘圆角进度条、细滚动条、按工作区自适应窗口尺寸；右侧状态栏滚动条留出圆角边距并缩至 6px；v0.2.2 发布 |


### 7.0 WPF 轻量化要点（2026-12-16）

- WinUI 3 自包含方案受 .NET 运行时 + Windows App SDK 限制，无法达到小工具所需体积；改用 WPF + .NET Framework 4.8 后，运行库由 Windows 系统提供。
- 保留 `WorkbenchViewModel` 状态/命令/引导逻辑；WinUI XAML 全部换成 WPF `MainWindow`（亮色简洁单页，日志/进度仍合并 Dispatcher 回调）。
- 兼容改造：`FileSystemEnumerable` → Win32 `FindFirstFileExW` 快速枚举；`System.Text.Json` → `DataContractJsonSerializer`；`Parallel.ForEachAsync` / `File.OpenHandle` / `UnixEpoch` / `TrimEntries` / Range / 解构等替换为 net48 可用实现；加 `IsExternalInit` 垫片与全局 `System.IO` using。
- 发布：Costura.Fody 将 `Microsoft.Data.Sqlite` / SQLitePCLRaw / `e_sqlite3.dll` 嵌入单个 EXE；`CreateTemporaryAssemblies=true` 解决 SQLitePCLRaw 读取 `Assembly.Location` 为空的问题。
- 验证：合成数据端到端 23 项断言通过（扫描、永久清理、按画质补回、三范围硬链接去重、空间汇报、二次确认取消）；WPF UI Automation 验证 `ScanButton` 触发重新扫描成功。
- 旧 WinUI 版本 Release `v0.1.0`–`v0.1.2` 由 WPF `v0.2.0` 取代。

## 历史验证基准（真实 Pic 数据）

- 月份 49；Ori 文件 540,926 / 基名 537,855；去重 42,129 组 / 128,183 副本 / 44.12 GB。
- 增量缓存：命中 540,929 / 新哈希 13（参考 Python 版数据库）。
- 服务层曾用真实数据只读对照数字一致；WPF 版本回归以合成目录全链路 + UI Automation 为主。

## 注意事项

- 硬链接依赖 NTFS；备份/同步工具可能展开副本。
- 清理默认移入回收站（空间未释放）；永久删除不可恢复；补回默认复制。
- 任务中断后检查 `Ori/*.qqdedup.tmp`；`.qqdedup.tmp` 残留确认无任务后可清理。
- 首次使用先备份；仅在本机处理，不上传数据。
