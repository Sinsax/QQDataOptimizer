# QQDataOptimizer

QQ NT 本地数据维护工具（C# / WPF，.NET Framework 4.8）：扫描、清理缩略图、补回原图、NTFS 硬链接去重。

## 下载

从 [Releases](https://github.com/Sinsax/QQDataOptimizer/releases/latest) 下载 `QQDataOptimizer-vX.Y.Z.exe`（约 1.4 MB），双击运行。

- 64 位 Windows 10 19041+ / Windows 11（系统自带 .NET Framework 4.8）
- 无需安装 .NET 运行时；首次启动会临时解包内嵌依赖

## 功能

- 扫描图片、表情、视频，统计文件数与占用
- 清理有原图对应的多余缩略图（默认移入回收站，可选永久删除）
- 按实际像素选最高画质档位补回缺失原图（默认复制）
- MD5 增量缓存 + NTFS 硬链接去重
- 单页 WPF 界面：进度、可停止、运行日志、空间汇报、二次确认

清理、补回会改动或删除文件，使用前请备份；去重需 NTFS。数据不离开本机。

## 从源码构建

需要 Visual Studio 2022（.NET 桌面开发工作负载）与 .NET SDK。

```powershell
$msbuild = "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe"
& $msbuild "./QQDataOptimizer.csproj" /restore /p:Platform=x64 /p:Configuration=Release /m /v:m
./bin/x64/Release/net48/QQDataOptimizer.exe
```

Release 构建由 Costura.Fody 合并为单个 EXE。发布资产命名为 `QQDataOptimizer-v<version>.exe`。

## 说明

- 配置、数据库、日志：`%LOCALAPPDATA%\QQDataOptimizer\`
- 详细说明：[docs/logging-and-usage.md](docs/logging-and-usage.md)
