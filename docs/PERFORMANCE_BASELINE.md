# 性能基线摸底（2026-12-18）

分支 `performance-optimization` 的第一轮摸底结论。基线测量的目的：先定位真实瓶颈，再动手，避免盲改。

> 本文档前半部分是摸底基线，第 4 节是优化完成后的前后对比。

## 1. 环境与构建基线

| 指标 | 基线值 |
|------|--------|
| `dotnet build DAP.slnx`（增量） | 18 s，0 警告 0 错误 |
| `dotnet test DAP.slnx` | 1008 例全绿，13 s |
| WASM Debug 产物 | 53 MB（含 pdb；`MapStaticAssets` 已启用预压缩协商，Release 无需处理） |

## 2. 静态扫描结论（按影响排序）

### P1（确定收益，直接优化）

| 编号 | 位置 | 问题 | 量级 |
|------|------|------|------|
| B-1 | `DataAcquisitionPlatformService.SyncLocalCollectionPointsAsync` | foreach 内逐点 `GetByCodeAsync`，N 个点 = N 次数据库往返 | 上限 2000 点 → 最多 2000 次往返 |
| B-2 | `ParkEnergyQueryService.GetOverviewAsync` | 串行最多 8 次查询往返（meters 1 + current/previous 各 3 + 负荷 1），两期间窗口独立却串行执行 | 8 次往返/请求 |
| F-2 | `ManagedDataDefinitionDetails.razor.cs` | 计算属性无缓存：`ConfigurationItems`/`BusinessTagItems`/`FormatJson` 每渲染 5 次 JSON 解析；`HistoryTrendRecords` 每渲染 ~12 次 `OrderBy+ToArray`（多个消费方每次 get 重算）；详情页自动刷新循环每秒渲染 | 每秒 5 次 JSON 解析 + 12 次排序/页 |

### P2（次级收益）

| 编号 | 位置 | 问题 | 量级 |
|------|------|------|------|
| B-3 | `PostgreSqlPlatformReadRepository.GetDashboardOverviewAsync` | Dapper 串行 3 次往返（summary + latestRecords + collectionPoints） | 3 次往返/请求，仪表板为常开页 |
| B-4 | `Program.cs` | API JSON 响应无输出压缩 | 采集点/节点列表 JSON 数十 KB 级 |

### 评估后不改动的项

| 位置 | 结论 |
|------|------|
| `PlatformAutoRefresh.razor.cs` 暂停态渲染 | 初判「暂停时每秒渲染」经逐行复核不成立：`continue` 在 `StateHasChanged` 之前，暂停时跳过渲染。Enabled 时每秒渲染由倒计时文本变化驱动，属必要渲染 |
| `ParkEnergyQueryService.GetDictionaryAsync`（串行 4 个小字典查询） | 字典表仅几十行，4 次内网往返 < 4 ms，合并收益低于改写风险 |
| 桌面端 `AutoRefreshPageViewModelBase` | DispatcherTimer 按间隔触发、页面不可见停表，设计健康；Avalonia 属性绑定为变更通知驱动，无「每渲染重算」问题 |
| 认证热路径（`UserSessionValidator`） | 已有 30 秒会话快照缓存，每请求不重复查库 |
| WASM 静态资产 | `MapStaticAssets` 预压缩协商已就位 |
| `ParkEnergyAggregator` 聚合算法 | 分组 + 字典，O(n)，无需优化 |
| 同步阻塞（`.Result`/`.Wait()`） | 全仓库扫描无命中 |

## 3. 基线口径说明

优化前后对比采用**结构性指标**（数据库往返次数、无效渲染次数、每渲染重复计算次数）而非墙钟微基准：

- 结构性指标可复现、不随机器负载抖动；
- 本机沙箱无法代表生产网络 RTT，墙钟数字反而误导；
- `dotnet build/test` 时间作为回归护栏（优化后不得劣化）。

## 4. 优化前后对比

### 数据库往返次数（每请求）

| 场景 | 优化前 | 优化后 | 降幅 | 实现方式 |
|------|--------|--------|------|----------|
| B-1 采集点批量同步（N 个点） | N + 1 次（逐点查询 + 1 次保存；上限 2000 点 = 2001 次） | 2 次（批量 IN 查询 + 1 次保存） | 2000 点场景往返减少 99.9% | 一次 `GetByCodesAsync` 预取 + 编码字典匹配；同批次新建实体也注册进字典 |
| B-2 园区能耗总览 | 8 次串行（meters 1 + 本期/上期聚合各 3 + 负荷曲线 1） | 5 次（meters 1 + 两期合并聚合 3 + 负荷曲线 1） | -37.5% | 两期窗口并集读数 + 每表双条件聚合基线（`MAX(CASE WHEN)`）一次取回；聚合器自行筛窗口，口径不变 |
| B-3 仪表板总览 | 3 次串行（汇总 + 最近记录 + 点位清单） | 1 次（多结果集） | -66.7% | Dapper `QueryMultiple`，三段 SQL 一次往返 |

### 响应传输

| 场景 | 优化前 | 优化后 | 实现方式 |
|------|--------|--------|----------|
| B-4 API JSON 响应 | 未压缩全量传输（列表类 JSON 随台账增长到几十 KB 级） | Accept-Encoding 协商 Brotli/Gzip | `AddResponseCompression`（仅 `application/json`；静态资产仍走 `MapStaticAssets` 预压缩协商，HTTPS 压缩保持默认关闭防 BREACH） |

### 前端渲染成本（节点详情页，自动刷新开启时每秒 1 次渲染）

| 指标 | 优化前（每秒） | 优化后（每秒） | 实现方式 |
|------|----------------|----------------|----------|
| F-2 JSON 解析次数 | 5 次（配置字典 2×、业务标识字典 2×、代码面板美化 1×） | 0 次 | `LoadAsync` 成功后 `BuildDisplayCaches()` 预计算派生缓存 |
| F-2 排序/数组分配 | ~12 次 50 元素 `OrderBy + ToArray`（`HistoryTrendRecords` 属性每个消费方每次 get 重算）+ 2 次 `Min/Max` | 0 次 | 同上；属性改为读缓存字段，razor 引用签名不变 |

### 回归护栏

| 指标 | 基线 | 优化后 | 结论 |
|------|------|--------|------|
| `dotnet build DAP.slnx` | 18 s，0 警告 0 错误 | 10 s，0 警告 0 错误 | 无回归（增量缓存差异） |
| `dotnet test DAP.slnx` | 1008 例全绿，13 s | 1008 例全绿，13.7 s | 无回归 |
| 能耗口径单测（Sqlite 真库） | 67 例 | 67 例全绿 | 两期合并查询口径与逐期查询完全一致 |

### 顺带修复的逻辑问题

| 位置 | 问题 | 处置 |
|------|------|------|
| `SyncLocalCollectionPointsAsync` | 同一请求里重复编码：原逐点查询在保存前查不到刚新建的实体（tracker 中 Added 状态不参与查询结果），第二个同码点会再建一个实体，保存时撞唯一索引或产生重复行 | 批量化后新建实体即时注册进编码字典，重复编码走更新分支，与「已存在」语义一致 |

