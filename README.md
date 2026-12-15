# QQDataOptimizer

QQ NT 本地数据维护工具（C# / WinUI 3）：扫描、清理多余缩略图、补回缺失原图，并用 NTFS 硬链接去重。

> 仅在本机处理，不上传数据。清理/补回会改动或删除文件，使用前请备份；去重需 NTFS。

![空间占用汇报（测试数据）](docs/screenshots/space-report-dark.png)

## 功能

- 扫描图片、表情、视频，统计文件数与占用
- 清理已有原图对应的多余缩略图（默认移入回收站，可选永久删除）
- 补回缺失原图，按实际像素选最高画质档位（默认复制）
- 同内容文件 MD5 + SQLite 增量缓存 + NTFS 硬链接去重
- 单页界面：后台进度、可停止、运行日志、空间汇报、二次确认

## 下载

从 [Releases](https://github.com/Sinsax/QQDataOptimizer/releases/latest) 下载 `QQDataOptimizer.exe`（约 69 MB），双击运行。

- 系统：64 位 Windows 10 19041+ / Windows 11
- 单文件自包含发布，无需解压或另装 .NET / Windows App SDK 运行时
- 首次启动会解压运行库到临时目录（约 2 秒），之后启动更快

## 从源码构建

需要 .NET SDK 9 与 Visual Studio 2022（“通用 Windows 平台开发”工作负载）。

```powershell
$msbuild = "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe"
& $msbuild ".\QQDataOptimizer.csproj" /restore /p:Platform=x64 /m /v:m
.\bin\x64\Debug\net9.0-windows10.0.19041.0\QQDataOptimizer.exe
```

若 VS 安装路径不同，请修改 `QQDataOptimizer.csproj` 中的 `AppxMSBuildToolsPath`。

## 数据与说明

- 配置、数据库与日志：`%LOCALAPPDATA%\QQDataOptimizer\`
- 详细说明：[docs/logging-and-usage.md](docs/logging-and-usage.md)
