# QQDataOptimizer

QQ NT 版本地数据维护工具，使用 C# 与 WinUI 3 构建的单页图形界面。用于扫描本地 QQ 数据目录，清理多余缩略图、补回缺失原图，并通过 NTFS 硬链接合并重复文件。

> 应用只在本机读写所选目录，不上传任何文件。清理、补回会改动或删除文件，使用前请先备份数据；建议先在测试目录验证，或只启用无损的「合并重复文件」。

![空间占用汇报（测试数据）](docs/screenshots/space-report-dark.png)

## 功能特性

- **扫描数据**：按图片（`Pic`）、视频（`Video`）、表情（`Emoji`）统计文件数量与占用空间，扫描快照写入 SQLite 数据库。
- **清理多余缩略图**：仅处理已有原图（Ori）的缩略图（Thumb）；支持移入回收站（默认）或永久删除，并在执行后复核剩余数量。
- **补回缺失原图（promote）**：对缺失原图但有缩略图记录的文件，按图片实际像素面积选择最高画质档位（`720` / `0` / `198`），默认复制回 `Ori`，也可选择移动模式。
- **合并重复文件（dedup）**：按大小初筛并计算 MD5，使用 SQLite 增量哈希缓存；对内容相同的文件建立 NTFS 硬链接，只保留一份物理数据，文件名、目录结构和访问路径不变。
- **多类型范围**：图片、表情、视频可任意多选；清理与补回仅对图片开放，表情和视频只支持去重。
- **单页工作台**：扫描 → 选择对象 → 选择操作 → 确认 → 执行都在同一页完成；扫描前选项锁定，避免误操作。
- **后台执行与可控停止**：扫描和优化在独立后台线程运行，可随时停止；已完成的阶段结果保留。
- **安全默认**：默认只勾选无损的「合并重复文件」；清理与补回默认关闭；数据库中已有优化历史时，再次执行前会弹出二次确认（默认取消）。
- **结果可读**：执行后显示「空间占用汇报」，区分永久删除、回收站待释放、硬链接释放与复制新增占用；右侧显示最近操作与状态，日志持久化到本地文件。

## 系统要求

- Windows 10 19041 及以上 / Windows 11，x64
- .NET SDK 9.0
- Visual Studio 2022，安装「通用 Windows 平台开发」工作负载（提供 Windows App SDK 的 PRI/MSBuild 任务）
- NuGet 包（构建时自动还原）：`Microsoft.WindowsAppSDK 1.7.250606001`、`Microsoft.Data.Sqlite 9.0.0`

## 构建与运行

在仓库根目录打开 PowerShell：

```powershell
$msbuild = "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe"

# 调试构建（x64）；首次会还原 NuGet 包
& $msbuild ".\QQDataOptimizer.csproj" /restore /p:Platform=x64 /m /v:m

# 运行
.\bin\x64\Debug\net9.0-windows10.0.19041.0\QQDataOptimizer.exe
```

发布为自包含的 win-x64 版本（无需目标机器另装 .NET 运行时与 Windows App SDK 运行时）：

```powershell
& $msbuild ".\QQDataOptimizer.csproj" /restore /p:Platform=x64 /p:Configuration=Release /p:RuntimeIdentifier=win-x64 /p:SelfContained=true /p:PublishDir=.\publish\ /t:Publish
.\publish\QQDataOptimizer.exe
```

说明：

- 请使用 Visual Studio 的 MSBuild；`dotnet build` 可能在 XamlCompiler 阶段静默失败。
- 项目文件中的 `AppxMSBuildToolsPath` 默认指向 Visual Studio 2022 Community 的 `AppxPackage` 目录。若安装位置或版本不同，请修改该属性，或通过 `/p:AppxMSBuildToolsPath=...` 传入实际目录。
- 调试构建输出依赖本机 .NET 9 运行时；也可以使用上面的发布命令生成自包含目录后再分发。

## 使用方法

1. 启动 `QQDataOptimizer.exe`，在第 0 步选择 QQ NT 数据目录（通常为 `...\Tencent Files\<QQ号>\nt_qq\nt_data`，其下包含 `Pic`、`Video`、`Emoji`）。
2. 点击「扫描全部 / 重新扫描」，等待数据统计完成。
3. 在「要处理什么？」选择图片、表情或视频，在「要做什么？」勾选需要的操作；右侧摘要会说明本次将执行的内容。
4. 核对确认摘要后点击「开始执行」。如果该数据库已有历史操作，会先弹出二次确认框；默认按钮为「取消」。
5. 观察进度、运行日志与完成后的空间汇报；可在右栏底部「打开日志文件夹」查看完整日志。

右栏「高级选项与诊断」中还可设置月份筛选、重建哈希缓存、数据库路径、诊断日志与 CSV 导出。

## 安全与限制

- 清理默认移入回收站，**清空回收站前不会释放磁盘空间**；永久删除不可恢复。
- 补回原图默认使用复制，源缩略图保留；移动模式会改动源文件位置。
- 去重依赖 NTFS 硬链接，仅适用于 NTFS 卷；备份或同步工具可能把硬链接展开为多份副本。
- 程序中断后可能在数据目录残留 `*.qqdedup.tmp`，确认无任务运行后可检查清理。
- 首次使用建议先备份 QQ 数据目录；任何会修改数据的操作都请自行确认必要性。

## 数据与日志位置

- 应用配置：`%LOCALAPPDATA%\QQDataOptimizer\settings.json`
- 数据库：`%LOCALAPPDATA%\QQDataOptimizer\QQDataOptimizer.db`（可在高级选项中自定义）
- 日志：`%LOCALAPPDATA%\QQDataOptimizer\logs\qqdo-yyyyMMdd.log`，按天保存，默认保留 14 天

## 目录结构

```text
.
├── App.xaml / App.xaml.cs        应用入口与主题样式
├── MainWindow.xaml(.cs)          单页工作台外壳
├── Common/                       MVVM 基类与公共状态
├── Controls/                     进度、日志与右侧状态栏控件
├── Services/                     扫描、清理、补回、去重、SQLite 缓存与日志
├── Views/                        单页工作台页面与 ViewModel
├── docs/                         使用说明、设计文档与截图
├── AGENTS.md                     开发上下文与验证基准
├── PLAN.md                       开发计划与阶段记录
└── QQDataOptimizer.csproj        .NET / WinUI 3 项目文件
```

更多实现与操作细节见 [运行日志、界面引导与扫描进度](docs/logging-and-usage.md)。
