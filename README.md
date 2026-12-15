# QQDataOptimizer

QQ NT 本地数据维护工具（C# / WPF，.NET Framework 4.8）：扫描、清理多余缩略图、补回缺失原图，并用 NTFS 硬链接去重。

> 仅在本机处理，不上传数据。清理/补回会改动或删除文件，使用前请备份；去重需 NTFS。

## 功能

- 扫描图片、表情、视频，统计文件数与占用
- 清理已有原图对应的多余缩略图（默认移入回收站，可选永久删除）
- 补回缺失原图，按实际像素选最高画质档位（默认复制）
- 同内容文件 MD5 + SQLite 增量缓存 + NTFS 硬链接去重
- 单页 WPF 界面：后台进度、可停止、运行日志、空间汇报、二次确认

## 下载

从 [Releases](https://github.com/Sinsax/QQDataOptimizer/releases/latest) 下载 `QQDataOptimizer.exe`（约 1.4 MB），双击运行。

- 系统：64 位 Windows 10 / 11（.NET Framework 4.8 随系统提供）
- 单个 EXE，已内嵌 SQLite 依赖，无需安装运行时或解压

## 从源码构建

需要 Visual Studio 2022（.NET 桌面开发工作负载）、.NET Framework 4.8 目标包与 .NET SDK。

```powershell
$msbuild = "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe"
& $msbuild "./QQDataOptimizer.csproj" /restore /p:Platform=x64 /p:Configuration=Release /m /v:m
./bin/x64/Release/net48/QQDataOptimizer.exe
```

Release 构建由 Costura.Fody 合并为单个 `QQDataOptimizer.exe`；首次运行会临时解包内嵌依赖。

## 数据与说明

- 配置、数据库与日志：`%LOCALAPPDATA%\QQDataOptimizer\`
- 使用说明：[docs/logging-and-usage.md](docs/logging-and-usage.md)
