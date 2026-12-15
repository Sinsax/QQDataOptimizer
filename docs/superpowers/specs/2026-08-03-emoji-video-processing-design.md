# Emoji/Video 数据处理设计

日期：2026-08-03
状态：已确认（用户批准）

## 背景

工作台范围选择已支持 图片/Emoji/Video/全部，去重后端（DedupService.ResolveScope emoji/video/all）阶段 2 已支持。
真实数据探查结论：

| 数据源 | 结构 | 关键数字 | 处理 |
|---|---|---|---|
| Pic | YYYY-MM\Ori\Thumb（图片） | 54 万 Ori | 清理/提升/去重（已实现） |
| Video | YYYY-MM\Ori\md5.mp4 + Thumb\md5_0.png（与 Pic 同构） | Ori 9,919（跨月重复 702）、Thumb 70,119 | **仅去重**（≈3GB） |
| Emoji\emoji-recv | YYYY-MM\Ori\md5.jpg（43 月，166,715 文件） | 唯一 63,480，重复 103,235 | **仅去重**（≈1.5GB） |
| Emoji\personal_emoji | Ori\*.jpg + Thumb\同名.png（947/863） | 量小 | 不动 |
| Emoji\marketface 等 | 图标/资源 | 130 小文件 | 不动 |

md5 内容寻址命名：同名=同内容，跨月重复为 QQ 重复下载；去重（size+md5 分组+硬链接）直接适用且安全。

## 设计决策（用户确认）

- Video 仅去重（不做清理——收益 280MB 低；不做提升——png 缩略图≠原视频）
- Emoji 仅去重（结构不统一，不提供清理）
- 图片范围不变（清理/提升/去重）；全部范围 = 清理/提升（图片部分）+ 去重（all）
- 工作台范围-功能置灰逻辑现状已符合，不改

## 改动

### 1. ScanStateService 多数据源统计
- `ScanDataSourceStatsAsync(dir, scope, dbPath, progress, ct)`：枚举目录全部文件数+字节数，UpsertDataSource(scope, dir, files, size)
- `ScanAllSourcesAsync(dataRoot, dbPath, progress, ct)`：Pic（现有 ScanAllAsync）+ Video 按月目录统计 + Emoji 全递归统计

### 2. 首页扫描全部数据源（OverviewViewModel.ScanAsync → ScanAllSourcesAsync）
- DataSourceText 三行状态（Pic/Video/Emoji，来自 data_sources）

### 3. 右栏数据源状态真实化（RightPanelControl.Refresh）
- Video/Emoji 行显示 文件数/扫描时间（有 data_sources 行时）；未扫描显示"未扫描"

### 4. 去重后端零改动
- ResolveScope/WorkflowService/PruneCacheAsync 已支持 emoji/video/all
- 验证：svc-test Video 结构测试目录全链路；真实数据只读扫描报告对照（emoji 103,235 份/1.5GB；video 702 份/~3GB）

### 5. 不做（YAGNI）
Video/Emoji 清理、提升、marketface/资源包、Video 扫描快照（仅统计行）

## 风险
- Emoji/Video 首次去重全量哈希 1~3 分钟（有进度+可取消）
- 首页扫描按钮耗时增至 ~3 秒（有进度显示）
