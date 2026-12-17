# AGENTS.md — QQDataOptimizer 开发上下文

给后续开发 agent 的环境、命令、架构与验证基准。

## 仓库位置

- 本地工作区的 Git 仓库根为 `src/QQDataOptimizer`（即项目根）；`AGENTS.md`、`PLAN.md`、`docs/` 均位于仓库根内。
- 外层 `QQDataOptimizer` 目录仅保留 `src/` 与本机快捷方式 `QQDataOptimizer.lnk`，方便启动，不属于仓库内容。

## 当前实现

- 桌面 UI：**WPF / .NET Framework 4.8（net48）**，SDK 风格 csproj（`Microsoft.NET.Sdk` + `UseWPF`），x64。
- 单 EXE 分发：`Costura.Fody 6.2.0` 在 Release 构建时合并托管 DLL 与原生 `e_sqlite3.dll`。`FodyWeavers.xml` 必须保留 `CreateTemporaryAssemblies="true"`，否则 SQLitePCLRaw 会因 `Assembly.Location` 为空而报原生库路径非法。
- 数据库：`Microsoft.Data.Sqlite 9.0.0`（netstandard2.0）+ `SQLitePCLRaw.bundle_e_sqlite3`；兼容已有旧版 SQLite 数据库。
- 选择的框架：WPF 轻量版（2026-12-16 从 WinUI 3 迁移）；单 EXE 约 1.4 MB，Win10/11 自带的 .NET Framework 4.8 运行，无需打包 .NET 运行时。
- 仅文件夹选择器使用 `System.Windows.Forms.FolderBrowserDialog`；数据库/CSV 用 WPF `Microsoft.Win32` 对话框。
- 运行日志：`Services/AppLog.cs`，写 `%LOCALAPPDATA%\QQDataOptimizer\logs\qqdo-yyyyMMdd.log`，按天、保留 14 天、逐行追加关闭。
- 配置：`%LOCALAPPDATA%\QQDataOptimizer\settings.json`，由 `DataContractJsonSerializer` 读写（字段与旧版一致）；环境变量 `QQDATAOPTIMIZER_CONFIG_DIR` 可覆盖配置/日志/默认 DB 目录（测试隔离用）。

## 环境与构建

- Windows 10/11 x64；.NET Framework 4.8 目标包（VS 2022 的 .NET 桌面开发工作负载带）。
- 构建用 Visual Studio 2022 的 MSBuild（当前为 17.14.51）；SDK 风格项目由已安装的 .NET SDK 提供 `Microsoft.NET.Sdk`。
- 不要用 `dotnet build`：WPF 旧目标在 dotnet CLI 下可能缺少 JSON 资产或 XAML 任务；统一用 VS MSBuild。

```powershell
$msbuild = "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe"

# Release 构建（还原 NuGet 并产出单个 QQDataOptimizer.exe）
& $msbuild "./QQDataOptimizer.csproj" /restore /p:Platform=x64 /p:Configuration=Release /m /v:m
./bin/x64/Release/net48/QQDataOptimizer.exe

# Debug 构建（输出目录 net48\）
& $msbuild "./QQDataOptimizer.csproj" /restore /p:Platform=x64 /p:Configuration=Debug /m /v:m
./bin/x64/Debug/net48/QQDataOptimizer.exe
```

- 输出根目录除 `QQDataOptimizer.exe` 外还会有 `.pdb`、`.exe.config`；**发布时只取 EXE 即可**（已验证单独复制到空目录能启动并正常使用 SQLite）。
- 第一次在无缓存环境还原包需要访问 NuGet（`Microsoft.Data.Sqlite 9.0.0`、`Costura.Fody 6.2.0`）。
- `FodyWeavers.xsd` 是 Fody 自动生成的编辑提示文件，随仓库保存；`bin/`、`obj/` 已在 `.gitignore`。

## 目录结构

```
QQDataOptimizer/
├── QQDataOptimizer.csproj        net48 WPF 项目（引用 Microsoft.Data.Sqlite、Costura.Fody）
├── App.xaml / App.xaml.cs        WPF 应用入口、启动日志、全局异常钩子
├── MainWindow.xaml / .xaml.cs    轻量单页工作台：界面 + 日志/进度合并/侧栏加载/确认框
├── app.manifest                  DPI 感知与其他系统清单
├── FodyWeavers.xml / .xsd        Costura 配置（CreateTemporaryAssemblies=true）
├── GlobalUsings.cs               WPF SDK 隐式 using 不含 System.IO，需全局引入
├── Common/                       MVVM 基类、AppState、UiFormat、WPF 值转换器、IsExternalInit 垫片
├── Services/                     纯 .NET 服务层（见下）
├── Views/WorkbenchViewModel.cs   单页工作台状态/命令/引导/流程（命名空间 Views 保留）
└── docs/                         使用说明与历史设计文档
```

## 服务层（Services/，纯 .NET，无 UI 引用）

| 文件 | 用途 |
|---|---|
| `Constants.cs` | 后缀正则、已知扩展名、基名提取 |
| `FastFileEnumerator.cs` | Win32 `FindFirstFileExW` 快速枚举文件（替代 net9 的 `FileSystemEnumerable`） |
| `PicScanner.cs` | 月份发现、`Ori` 基名集合、`Thumb` Safe/Keep/KeepVariants 分类 |
| `ScanStateService.cs` | 扫描快照、全源统计写入 `data_sources`、递归统计 Video/Emoji |
| `HashCacheDb.cs` | SQLite `hash_cache` / `ops_log` / `data_sources` |
| `CleanService.cs` | 清理 Thumb（回收站/永久删除）与复核 |
| `RecycleBinService.cs` | `SHFileOperationW` 批量回收站 |
| `PromoteService.cs` | 缺失原图补回（按实际像素面积选最高画质档位）与复核 |
| `DedupService.cs` | 内容 MD5 分组、NTFS 硬链接执行与复核 |
| `ImageHeader.cs` | 读取 PNG/JPEG/GIF/BMP/WebP 像素尺寸（只读文件头） |
| `WorkflowService.cs` | 扫描 → 清理 → 提升 → 去重 一键编排 |
| `ProcessingStateService.cs` | 依据最新扫描 + `ops_log` 推导三类操作完成状态 |
| `Settings.cs` | `DataContractJsonSerializer` 配置读写与旧默认顺序迁移 |
| `AppLog.cs` / `OpsSummary.cs` / `ProgressInfo.cs` / `TextUtil.cs` | 日志、摘要、进度、net48 拆分工具 |

关键行为与安全默认（与旧版一致，改动需验证）：
- 默认只勾选去重（`DoDedup=true`）；清理/补回默认关闭；清理默认移入回收站，补回默认复制。
- 仅图片可清理/补回；表情、视频只支持去重。
- Promote 画质：`_720`（实测 1080–1280px 级）> `_0`（648px 级）> `_198`（198px 级）；由 `ImageHeader` 按实际像素面积优先，目标 `Ori/<base><ext>` 已存在则跳过。
- Dedup 主副本 = 组内最早写入；`File.Move(path,tmp)` → `CreateHardLinkW(dst,primary)` → `File.Delete(tmp)`，失败必须回滚 tmp；文件 ID 相同则视为已链接跳过。
- CreateHardLinkW 返回 FALSE 不会抛异常，必须检查返回值。
- 去重范围 `ori`/`emoji`/`video`/`all` 或逗号组合；默认 `DedupMinSize=4096`、`DedupThreads=8`。
- 清理/补回/去重要求对应目录存在；任何阶段取消抛 `OperationCanceledException`，已完成阶段结果保留。
- 源数据根：`<QQ数据根目录>\nt_qq\nt_data`；Pic 结构 `YYYY-MM\Ori` + `Thumb`；Video `YYYY-MM\Ori`；Emoji 递归 `Emoji\emoji-recv\`。

## WPF UI 要点

- `MainWindow` 以 `DataContext = VM` 绑定 `Views.WorkbenchViewModel`；启动 `Loaded` 时设置 `AppState.WindowHandle`、`VM.Init()`、刷新侧栏。
- `VM.Log` 追加到 `LogBox`（跨线程 `Dispatcher.BeginInvoke`，只保留最近 200 行）；`VM.ProgressReport` 对高频进度采用“只保留最新一条 + 合并一次 Dispatcher 回调”。
- `VM.PropertyChanged` 中 `IsScanButtonHighlighted` / `IsExecuteButtonHighlighted` 更新 `ScanButton` / `ExecuteButton` 的样式（`PrimaryButton` / `SecondaryButton`）。
- `VM.ConfirmationRequested` → WPF `MessageBox.Show(... OKCancel, Warning, default:Cancel)`；`MessageBoxResult.OK` 返回 true。
- 侧栏 `RefreshSidebar` 在后台线程读取 `HashCacheDb`（数据源计数、最近扫描、最近 10 条 `ops_log`），通过 `Dispatcher.BeginInvoke` 更新文本与 `ObservableCollection<OpsItem>`。
- 高级选项（Expander）：月份筛选、重建哈希缓存、数据库路径/选择、日志目录、打开日志、导出 CSV。
- 没有 WinUI / Windows App SDK / XAML Islands 引用；不要重新引入 `Microsoft.UI.Xaml`。
- 窗口用 `WindowChrome` 自定义标题栏（`WindowStyle=None`，`CaptionHeight=58`），最小化/最大化/关闭在 `MainWindow.xaml.cs`；最大化时给 `RootLayout.Margin=7` 防裁切；构造时按 `SystemParameters.WorkArea` 限制默认宽高。
- 布局：左侧 `MainScroll`（Hero → 步骤0 → 步骤1|2 → 进度|步骤3 → 高级选项）；右侧 318px 状态栏固定底部按钮。
- 进度条为自绘 `ProgressTrack`（`ProgressFill` + `ProgressMarquee`），`SetProgressVisual(indeterminate, percent)` 驱动；不要换回默认 `ProgressBar`。
- `Common/WpfConverters.cs` 的 `IntEqualsConverter` 用于 `CleanMode` 的两个 `RadioButton`；类型用 `TypeChip` CheckBox 模板、操作用 `ActionCheck` + `CleanTile`/`PromoteTile`/`DedupTile` 选中变色。
- 窗口级隐式样式 `SlimScrollBar` 覆盖全部 ScrollBar；`InputTextBox` 是圆角 TextBox 模板（需要 `PART_ContentHost`）。

## net48 兼容注意事项（勿回退）

- `FileSystemEnumerable`/`EnumerationOptions` 不可用 → 使用 `FastFileEnumerator.EnumerateFiles(dir, recursive, ct)`（避免逐文件 FileInfo 开销；递归时跳过重解析点）。
- `StringSplitOptions.TrimEntries` 不可用 → `TextUtil.SplitTrimmed`。
- `System.Text.Json` 不可用 → `Settings` 使用 `DataContractJsonSerializer` + 私有 `SettingsDto`；保留 `System.Runtime.Serialization` 引用。
- `DateOnly`、`DateTime.UnixEpoch` 不可用 → `DateTime` / `new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc)`。
- `File.OpenHandle` / `RandomAccess` 不可用 → `new FileStream(...)` + `.SafeFileHandle` 传给 `GetFileInformationByHandle`。
- `Parallel.ForEachAsync` 不可用 → `Task.Run(() => Parallel.ForEach(...))`。
- `KeyValuePair` 解构、`string.StartsWith(char)`、`Span` 版 `FileStream.Read` 不可用 → 用 `.Key/.Value`、索引判断、先读 `byte[]` 再 `Span<byte> head = scratch`。
- record / init 需要 `Common/IsExternalInit.cs` 垫片；WPF SDK 的隐式 using 不含 `System.IO`，`GlobalUsings.cs` 提供 `global using System.IO;`。
- `Math.Clamp` → `Math.Min(Math.Max(...))`。

## 测试与验证

- 合成端到端测试（2026-12-16，net48 版）：在隔离目录创建 `Pic/2025-02/Ori`（3 文件）、`Thumb`（2 Safe + 2 Keep 两档位）、`Emoji` 2 个重复、`Video` 2 个重复；通过真实 `WorkbenchViewModel` 扫描 → 永久清理 2 → 复制补回选 `_720` → 去重 3 组/3 新链接；`Dedup.Verify` `missing=0, nlinkMulti=6`；23 项断言全部通过。
- UI Automation（WPF）：`ScanButton` 存在且可点击，点击后日志显示全源扫描完成，无错误；独立 Costura EXE 单文件启动约 1.7s，SQLite 原生库正常。
- 历史验证基准（真实 Pic 数据，C# 服务层与 Python 参考一致）：49 个月；Ori 文件 540,926 / 基名 537,855；去重报告 42,129 组 / 128,183 副本 / 44.12 GB；增量哈希缓存命中 540,929 / 新哈希 13。
- 当前 Release：`v0.2.2`（WPF 界面打磨版 + 侧栏滚动条修正）；旧版本已被取代。
- `%TEMP%` / `artifacts/` 下的测试目录、截图和探针不随仓库提交。

## 在 DSH 中展示本地图片

- 回复里引用工作区截图/图片时，Markdown 用**工作区相对路径**（如 `![说明](./artifacts/ui-v2.png)` 或 `artifacts/...`）；DSH 会按会话 cwd 解析（`ChatView.fileImages.resolve` → `resolveWorkspacePath`）。
- 不要写 `/F:/...`：前导斜杠会被当成盘根，实际解析成 `F:\F:\...` 导致 404、只显示 alt 文本。若必须用绝对路径，写原生 Windows 路径 `F:/...`。
- 更稳的展示方式：直接调用 `read_image` 工具让图片作为工具结果附件出现，不依赖 Markdown 路径解析。

## 数据与发布注意

- 不要提交个人 QQ 号、本机用户名/路径、真实数据库或日志；文档中一律使用 `<QQ数据根目录>` 等占位符。
- 清理默认移入回收站（空间未释放）；永久删除不可恢复；`*.qqdedup.tmp` 残留检查。
- 单文件 EXE 未签名，Windows SmartScreen 可能提示未知发布者。
- Release 资产使用带版本号的文件名 `QQDataOptimizer-v<version>.exe`，`SHA256SUMS.txt` 内也写该文件名；源码构建产物仍是 `QQDataOptimizer.exe`。
