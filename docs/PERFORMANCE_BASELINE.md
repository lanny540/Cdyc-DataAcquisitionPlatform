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

## 5. 代码整理记录（2026-12-18 第二轮）

### 拆分的过大函数

| 方法 | 拆分前 | 拆分后 |
|------|--------|--------|
| `DirectorySyncService.RunAsync` | 343 行 | ~85 行编排 + 8 个单一职责方法（目录读取防护 / 数据装载 / 部门解析 / 既有账号同步 / 建号 / 消失账号停用 / 收尾审计）；互斥锁生命周期保留在编排方法 |
| `AdminEndpoints.MapAdminEndpoints` | 317 行 | 主方法 7 行 + 按资源分 5 个注册方法（域 / 部门 / 用户 / 审计 / 目录同步） |
| `ParkEnergyQueryService.UpsertMeterAsync` | 149 行 | 主方法 ~40 行 + 校验（含总分表祖先环校验独立方法）+ 字段回写 + 共用 DTO 投影 |
| `ParkEnergyQueryService.UpsertOrgUnitAsync` | 129 行 | 主方法 ~45 行 + 校验（含上级关系/防环独立方法）+ 深度计算独立方法 |
| `ShiftSchedulingEndpoints.MapShiftSchedulingEndpoints` | 142 行 | 主方法 ~18 行 + 配置级 / 查看级两组注册方法 |
| `ParkEnergyEndpoints.MapParkEnergyEndpoints` | 139 行 | 主方法 ~10 行 + 读端点 / 写端点两组注册方法 |

### 消除的重复代码

| 重复模式 | 原规模 | 处置 |
|----------|--------|------|
| `AuthOperationResultDto → 204/400` 三元样板 | 4 个端点文件 17 处 | 收敛为 `EndpointResults.FromOperation` |
| `try/catch(ArgumentException) → Ok/BadRequest` 样板 | ParkEnergy 端点 3 处 | 收敛为 `EndpointResults.FromWriteAsync` |
| 能耗计量点 19 字段 DTO 投影 | `GetMetersAsync` 与 `UpsertMeterAsync` 各一份 | 提取为 `MeterDtoProjection` 共用 |

### 评估后不改动（本轮）

| 位置 | 结论 |
|------|------|
| `ParkEnergyAggregator.Aggregate`（160 行） | 领域核心口径算法，内部已有 accumulator 分层，51 例单测覆盖；一个方法内读完整口径比拆散更安全 |
| `AddPlatformAuthentication` / `AddPlatformPresentationServices`（151/140 行） | DI 注册清单而非逻辑，一个位置看全注册链的导航价值高于拆分 |
| 11 个页面 `LoadAsync/RefreshSilentlyAsync/catch` 样板 | 结构相似但字面各异（消息文案、状态字段不同）；WASM 客户端无自动化测试兜底，抽象基类涉及 razor 继承链改动，风险大于收益 |
| 100~137 行区间方法（OidcSignIn/UpdateDomainPage/NavigationView 等） | 100 行以下的方法拆分边际收益递减，且部分文件测试覆盖不全，本轮到此收手 |

### 回归护栏（第二轮）

构建 0 警告 0 错误；测试 1008 例全绿（目录同步 40 例、能耗 106 例针对性验证通过）。

## 6. 工程强化实施记录（2026-12-18 第三轮，提交 779b9eb 与后续提交）

按既定优先级落地的运维与测试基建：

| 项 | 实现 | 验证 |
|----|------|------|
| **P0 健康检查** | `/health`（存活：进程应答即 200，不查库避免雪崩误判）+ `/health/ready`（就绪：PG 探测，2 秒超时，Degraded 而非 Unhealthy） | 起站实测双探针 200；替换了旧的 `/api/health`（未登录 401 够不到且不查库的假健康端点） |
| **P1 可观测性** | 自建 `PlatformMetrics`（零依赖、Interlocked 计数 + 纳秒整数求和直方图）+ `/metrics` Prometheus 文本端点 + HTTP 黄金指标中间件（路由模板标签防高基数，认证网关之前统计 401/403） | 起站实测：401 归类 4xx、直方图桶正确；OTel Prometheus 导出器长期 beta 是选型自建的原因 |
| **P1 采集熔断** | `AcquisitionCircuitBreaker`（Closed→Open 跳过执行→冷却后单次半开试探→成功恢复/失败重开）；阈值 8 次、冷却 15 分钟，可配置；**熔断不停用节点**（隔离只挡无效重试，链路恢复即自动回归）；状态机迁移只打一条日志 | 9 例状态机测试全路径覆盖 |
| **P1 指标迁移** | 调度器与执行服务的 `System.Diagnostics.Metrics` 记录（原本无人消费）迁移到统一体系：执行计数（success/failure/timeout/breaker-skipped）、执行耗时、派发延迟、原始样本入库数、熔断节点数 gauge | 指标注册表 10 例测试 |
| **P2 bUnit 基建** | bUnit 1.40 + Moq 打桩；两类样板：`PlatformAutoRefresh` 组件契约（9 例：参数渲染/忙碌指示/开关换挡回传）与 `ManagedDataDefinitions` 页面加载（4 例：成功渲染/失败中文提示且不透传英文/空状态/搜索过滤） | 13 例全绿，MudBlazor 渲染管线打通 |
| **P3 阈值告警** | `AcquisitionAlertEvaluator`（后台评估：LastSuccessfulCommunicationAt 超 15 分钟判离线，不看 CommunicationStatus 文本）+ 冷却去抖（30 分钟）+ 恢复通知 + `WebhookAlertNotifier`（通用 JSON 载荷，失败只记日志不影响主服务）；`GET /api/alerts/offline` 实时查询（与通知同一规则） | 规则与冷却 10 例测试；未登录 401 |
| **P3 数据出口** | `GET /api/collection-data/export`：按历史查询口径导出 CSV（UTF-8 BOM、RFC 4180 转义、10 万行上限、31 天窗限制）；权限与数据范围与历史查询同入口 | 2 例测试（转义/越权拒绝） |

**默认关闭的开关**：告警评估 `PlatformAlerts:Enabled=false`（配置 webhook 后打开）；指标端点 `Metrics:Enabled=true`（公网部署需反向代理限源）。

### 未实施项说明（按用户选定范围）

| 项 | 状态 | 原因 |
|----|------|------|
| 采集点自动发现（从 Historian 标签浏览树导入） | 暂缓 | 依赖现场 Historian REST 的标签浏览端点形态，未实测前写接口是猜测；批量同步管道（2000 点 2 次往返）已就绪，验证 API 形态后接入成本低 |
| CI 流水线、备份演练、部署手册 | 未在本轮范围 | 用户选定范围为健康检查/可观测性/容错/bUnit/告警/数据出口 |

