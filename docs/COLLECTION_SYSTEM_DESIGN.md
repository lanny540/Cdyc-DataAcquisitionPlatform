# CDYC 采集系统：需求分析、整体方案与差距分析

> 状态：方案稿（2026-12-22）。本文回答三个问题：采集系统要做到什么（需求）、分几层怎么做（方案）、
> 现在的代码离方案还差什么（差距与解决路径）。现状结论均来自当前 dev 分支代码，逐条可复核。

---

## 一、需求分析

### 1.1 业务背景

平台服务钞纸、印钞、能源三个职能域：钞纸看班组能耗（四项原辅材料与能源指标 × 班次），
能源看园区经营（介质 × 组织 × 用途 × 系统），并规划数字孪生大屏。采集系统的职责是把
车间设备与仪表的数据**按时、按质、可审计**地送进 `collection_data_records` 与
`energy_readings`，支撑实时监视、历史查询、报表聚合与孪生展示。

### 1.2 功能需求

| 编号 | 需求 | 说明 |
|------|------|------|
| FR1 | 多源接入 | GE Historian（已接）、InfluxDB、MQTT、Modbus TCP/RTU、OPC DA、通用 HTTP API、设备 HTTP 主动上报 |
| FR2 | 点位管理 | 采集服务器主数据（连接+凭据）与节点配置分离；采集周期、启停、软删除、域归属与跨域共享 |
| FR3 | 调度采集 | 定时轮询 + 推模式（MQTT）；断线续采/窗口补采；失败退避与熔断；多实例互斥 |
| FR4 | 数据入库 | 幂等（点位+指标+源时间唯一）；源时间与入库时间分离；迟到旧值不覆盖首写 |
| FR5 | 数据服务 | 实时/历史查询 API（域授权过滤、陈旧判定、导出）；设备上报 API |
| FR6 | 展示 | Web 管理与查看、桌面只读、数字孪生大屏接真实数据 |
| FR7 | 监控告警 | 点位离线告警、阈值越限告警、数据陈旧告警；告警历史与恢复通知 |
| FR8 | 安全 | 服务器凭据落库加密；独立可吊销的设备身份；设备限流；配置写操作审计 |

### 1.3 非功能需求

| 编号 | 需求 | 目标 |
|------|------|------|
| NFR1 | 实时性 | 采集周期 5~300 秒可配（节点级）；展示端轮询 30 秒/1/3/5 分钟 |
| NFR2 | 可靠性 | 断线重连、窗口补采、指数退避（≤15 分钟）、熔断隔离、执行超时保护 |
| NFR3 | 数据完整性 | 重放/重传不产生重复样本；单点故障不丢已确认数据（推模式需本地缓冲） |
| NFR4 | 容量 | 按实测样本量与索引体积估算；支持分区、归档与留存策略 |
| NFR5 | 离线部署 | 静态资源本地化，无外部 CDN；现场断网页面可用 |
| NFR6 | 中文体验 | 用户可见异常一律中文结论（`UserFacingErrors.Describe`），细节只进日志 |

### 1.4 待确认清单（不臆造，实施前必须逐项确认）

1. 各协议现场设备/服务器型号与版本（尤其 OPC DA 还是 OPC UA）；
2. 各来源点位数量、采集周期与数据量级（决定分区与降采样是否必要）；
3. 现场是否已有 MQTT Broker，payload 报文格式由谁定；
4. Modbus 是否存在 RTU 串口（决定是否需要边缘代理）；
5. 历史样本留存年限与归档要求；
6. 告警通知渠道（现有 Webhook 的目标系统）；
7. 数字孪生工位与真实点位的映射表。

---

## 二、整体方案设计

### 2.1 总体架构

```text
┌─────────────────────────── 展示层 ───────────────────────────┐
│  Web（Blazor，管理与查看）   桌面（Avalonia，只读）   大屏/孪生  │
└──────────────┬───────────────────────────────────────────────┘
               │ API（域授权过滤）
┌──────────────┴──────────── 数据服务层 ────────────────────────┐
│ 实时/历史查询  │ 设备上报 API（设备身份+限流） │ 告警评估服务    │
└──────────────┬───────────────────────────────────────────────┘
               │ 幂等入库（点位+指标+源时间）
┌──────────────┴──────────── 存储层（PostgreSQL 17）────────────┐
│ collection_data_records（分区） │ 聚合表（分钟级） │ 告警事件表 │
└──────────────┬───────────────────────────────────────────────┘
               │
┌──────────────┴──────── 调度与采集层（执行器插件化）───────────┐
│ ManagedDataCollectionScheduler（轮询调度：退避/熔断/多实例互斥）│
│ IAcquisitionExecutor：Historian │ HTTP │ InfluxDB │ Modbus     │
│ MQTT 常驻订阅（推模式：连接管理 → 有界缓冲队列 → 批量入库）     │
└──────────────┬───────────────────────────────────────────────┘
               │
┌──────────────┴──────── 采集服务器主数据（server_connections）─┐
│ Historian REST │ InfluxDB │ MQTT Broker │ Modbus TCP │ HTTP API │
│ OPC（DA 需 Windows 独立代理进程，UA 可进程内）                  │
└────────────────────────────────────────────────────────────────┘
```

### 2.2 采集接入层：执行器插件化

把「一种采集方式 = 一个执行器」固化为接口，消除执行链路里唯一的
`switch { "Historian API" => ..., _ => 暂未实现 }`：

```csharp
/// <summary>按采集服务器类型注册的采集执行器。</summary>
public interface IAcquisitionExecutor
{
    /// <summary>该执行器服务的采集方式（对应 AcquisitionServerCatalog 常量）。</summary>
    string AcquisitionType { get; }

    /// <summary>调试读取（不入库）。</summary>
    Task<ManagedDataExecutionResultDto> DebugReadAsync(
        ManagedDataDefinition definition, CancellationToken cancellationToken);

    /// <summary>采集并入库，返回执行结果。</summary>
    Task<ManagedDataExecutionResultDto> CollectAsync(
        ManagedDataDefinition definition, CancellationToken cancellationToken);
}
```

- `ManagedDataExecutionService` 从 switch 改为按 `AcquisitionType` 解析执行器，
  超时/异常兜底、结果落库、点位通信状态回写留在服务壳层，执行器只管「读」；
- `ManagedDataCollectionScheduler.GetDefinitionsToDispatch` 的 Historian 类型过滤
  改为「目录内已注册执行器的类型」；
- 服务器/节点级字段沿用 `AcquisitionServerCatalog` 描述符，配置校验、掩码回显、
  凭据加密（`dp:v1`）全部复用，新增执行器不新增配置机制。

轮询型执行器（Historian/HTTP/InfluxDB/Modbus）全部走既有调度器：
同源串行、`MaxConcurrentSources` 限并发（1~8）、失败指数退避、连续失败熔断隔离、
`ExecutionTimeoutSeconds` 截止。推模式（MQTT）单独常驻连接，不进轮询调度。

### 2.3 缓冲与入库策略

- 轮询型：窗口/页读到的样本经 `IngestManagedSamplesAsync` 批量入库（先查后插 + 唯一索引兜底），
  重放安全；大窗口建议维持「每轮每节点一个窗口」节奏，不追求单轮大吞吐。
- 推模式（MQTT/设备上报/OPC 代理）：`Channel<T>` 有界队列（背压时丢弃最旧并计数告警），
  消费者攒批（如 200 条或 1 秒）批量入库；断线期间数据留在设备/代理侧，恢复后续传。
- 高吞吐场景（日增百万级样本）再评估 Npgsql binary COPY + `ON CONFLICT DO NOTHING`；
  当前规模 EF 批量插入已够用。

### 2.4 存储设计

- 主表 `collection_data_records` 按月声明式分区（RANGE on `collected_at`），
  主键调整涉及幂等唯一索引同步重建；分区预建 + 到期归档（detach 后导出）。
- 新增分钟级聚合表（点位 × 指标 × 分钟的 min/max/avg/last），由定时任务增量聚合；
  趋势/图表查询切聚合表，明细留给审计与精确查询。
- 留存策略配置化：明细保留 N 天（默认不删，启用后先归档再清理）。
- 告警事件表 `alert_events`（规则类型、点位、等级、状态机、触发/确认/恢复时间、详情）。

### 2.5 设备上报通道与安全

- 新表 `device_registrations`：设备编码、显示名、令牌哈希（PBKDF2，与账号体系一致）、
  允许写入的点位编码白名单、限流值、状态（启用/吊销）、最后通信时间。
- 新端点 `POST /api/device/ingest`：`X-Device-Token` 认证（独立于用户会话），
  只接受白名单内点位，按设备限流，写审计；令牌吊销立即 401，令牌仅创建时明文回显一次。
- 现有 `/api/collection-data/ingest` 保持为后台管理入口（人工会话），两者并存。

### 2.6 展示与孪生

- 孪生模拟器抽象为 `IRealtimeSampleProvider`，新增按点位映射取真实最新值的实现，
  配置开关切换；未映射的工位继续显示「—」而非模拟值。
- 大屏/孪生后续可升级 SSE/WebSocket 推送，替代页面轮询（演进项，非本期必需）。

---

## 三、现状盘点（代码对照）

### 3.1 已具备能力（不重复建设）

| 能力 | 实现位置 | 状态 |
|------|----------|------|
| 平台底座 | .NET 10 + PG 17 + EF Core/Dapper CQRS；三层授权（域→页面→权限点）、审计、限流、DataProtection 凭据加密（`dp:v1`） | ✅ 成熟 |
| 采集服务器目录 | `AcquisitionServerCatalog`：6 类型（Historian/InfluxDB/Modbus/MQTT/OPC DA/HTTP）字段描述符、校验、掩码 | ✅ 描述完整 |
| Historian 全链路 | UAA 自适应（password→client_credentials 回落）、CurrentValue/Raw/CurrentValueAndRaw、Raw 窗口补采（60 分钟窗口、100 条/页、32 页上限、空页推进、唯一键去重） | ✅ 现场已实测 |
| 调度内核 | `ManagedDataCollectionScheduler`：advisory lock 多实例互斥、同源串行/1~8 并发、指数退避（≤15 分钟）、熔断（8 次失败隔离 900 秒）、执行超时 120 秒 | ✅ 成熟 |
| 幂等入库 | 唯一索引 (point, metric, collected_at)；批量先查后插；`InsertedAt` 分离 | ✅ |
| 查询服务 | 实时/历史 API、域归属+共享过滤、陈旧判定（3×周期）、导出、越域 403 | ✅ |
| 能源独立链路 | `POST /api/park-energy/readings`（编码+抄见时刻幂等）、台账、GB/T 2589 折标聚合 | ✅ |
| 基础监控 | 离线告警规则+冷却+Webhook（默认关闭）；`dap.collection.*` 指标；连通性探测（Historian HTTP、其余类型 TCP 网络层） | ✅ 部分 |
| 调试工具 | 节点调试读取、HistoryApiTest、MqttTest（网络探测） | ✅ |

### 3.2 差距矩阵

| 编号 | 缺口 | 证据 | 严重度 |
|------|------|------|--------|
| G1 | 执行器只有 Historian 一种；HTTP API/InfluxDB/MQTT/Modbus/OPC DA 采集时返回「执行器暂未实现」 | `ManagedDataExecutionService.ExecuteReadAsync` 仅一个类型分支；调度器 `GetDefinitionsToDispatch` 也按 Historian 硬过滤 | 🔴 最高 |
| G2 | OPC DA 代理是空模板 | `DAP.Proxies.OpcDaProxy/Worker.cs` 仅每秒打日志；全解决方案无任何 OPC 依赖 | 🔴 |
| G3 | 无工业协议客户端库 | 各 csproj 无 MQTTnet/NModbus/InfluxDB.Client/OPC 库 | 🔴（随 G1 解决） |
| G4 | 设备上报无独立身份 | ingest 端点 `RequireAuthorization()` 走人工会话；README 自认需设备身份+限流 | 🔴 |
| G5 | 告警只有「离线」一种 | 无阈值越限/数据陈旧告警；无告警历史表；冷却内存态（重启清零）；Webhook 默认关 | 🟠 |
| G6 | 存储无治理 | `collection_data_records` 单表无分区、无留存策略（「本版本不启用自动删除」）、无降采样聚合，趋势查询全走明细 | 🟠 |
| G7 | 补采边界与对账缺失 | 不回扫迟到/修订数据、不补启用前历史（README 自认）；Historian vs 库样本数对账靠人工试运行 | 🟠 |
| G8 | 采集与 Web 同进程 | 调度器内嵌 BlazorWeb 宿主；Web 停机维护即断采；`MaxConcurrentSources` 默认 1 | 🟡 |
| G9 | 孪生是模拟数据 | `PaperMachineSimulator` 5 秒确定性模拟，未接真实样本 | 🟡 |
| G10 | MQTT/Modbus 仅表单与网络探测 | 目录字段齐全但无运行时；RTU 已明确提示「Web 端无法探测」 | 🟠（随 G1 解决） |

---

## 四、解决方案（按优先级）

### 阶段一：底座补齐（优先级最高）

**S1 执行器插件化框架（对应 G1/G3）**
- 新增 `IAcquisitionExecutor` + DI 注册字典；`ManagedDataExecutionService` 改工厂解析，
  调度器类型过滤改「已注册类型」；Historian 逻辑原样迁入第一个执行器，989 例测试护航，行为不变。
- 验收：Historian 全部用例通过；未注册类型仍给中文「暂未实现」提示。

**S2 通用 HTTP API 执行器（G1，成本最低）**
- 目录字段最全（方法/路径/认证/取值路径/超时），探测服务已实现 HTTP 读取；
  支持单值快照与时间段批量两种模式，取值路径复用现有 JSON 路径解析。
- 验收：HTTP 类型节点可调试读取、定时入库、退避/熔断全复用。

**S3 设备身份与上报通道（G4）**
- `device_registrations` 表 + `POST /api/device/ingest` + 设备令牌（PBKDF2 哈希、可吊销、
  白名单点位、设备级限流、审计）；`04_production_seed.sql` 同步登记脚本。
- 验收：吊销设备 401；白名单外点位拒绝；限流 429；审计可查。

### 阶段二：协议补齐

**S4 InfluxDB 执行器（G1）**
- 直接 `HttpClient` + Flux `range()` 查询（不引 InfluxDB.Client，与现有 HistoryApiProxyService
  风格一致）；窗口进度复用 `HistorianReadThrough` 语义；Token/Basic 双鉴权沿用目录字段。
- 验收：批量样本入库幂等；断线续采。

**S5 Modbus TCP 执行器（G1/G10）**
- 引入 FluentModbus；按从站+寄存器段批量读，`registerDataType` 换算 + `scale` 系数；
  走既有调度器（同源串行天然适配）；错误码映射中文。
- RTU 串口不在 Web 主机直连：经现场串口服务器转 TCP，或并入 S7 边缘代理上报。
- 验收：寄存器读数入库正确；从站无响应走退避与熔断。

**S6 MQTT 订阅执行器（G1/G10，推模式）**
- 引入 MQTTnet；每服务器一条常驻连接，订阅启用节点的 topic；消息入有界 Channel 队列，
  消费者攒批入库；QoS1 + 会话保持 + 断线指数重连；retain 消息仅作最新值不补历史；
  payload 约定 `{"ts": "...", "value": 0, "unit": "..."}`，缺 ts 按服务器接收时间并标记。
- MQTT 节点不进轮询调度，仅做通信状态巡检（超期未报按离线规则告警）。
- 验收：断电重启后 QoS1 不丢已确认消息；重复投递被唯一键去重。

### 阶段三：运营保障

**S7 告警增强（G5）**
- 新增 `alert_events` 表与规则引擎：Offline（已有规则复用）+ Threshold（点位上下限/死区/
  持续 N 样本）+ StaleData（超 3×周期未更新升级为告警）；评估服务每 30~60 秒扫描；
  状态机 Active→Acknowledged→Closed，恢复通知；冷却基于事件表天然持久化。
- 验收：告警产生/恢复/确认全链路有记录；重启不丢冷却状态。

**S8 存储分区、留存与降采样（G6）**
- 按月分区（先预建分区 + 迁移脚本，评估 pg_cron 自动建区）；留存配置化（先归档 detach 再清理）；
  分钟级聚合表 + 增量聚合任务，趋势查询切聚合表。
- 验收：历史查询 P95 明显改善；归档可导出复原。

**S9 采集对账（G7）**
- 每日按节点×窗口比对 Historian 返回样本数与库中样本数，差异清单页面化；
  可选迟到回扫窗口（配置化，默认关闭）。

### 阶段四：形态演进

**S10 OPC 分两步走（G2）**
- 第一步推 OPC UA（跨平台二进制协议，OPC Foundation .NET Standard 库，平台进程内执行器即可）；
  第二步 OPC DA：落地 `DAP.Proxies.OpcDaProxy` 为 Windows 服务（DA 基于 COM/DCOM 只能 Windows），
  代理侧本地缓存断点续传，向 `POST /api/device/ingest` 批量上报（复用 S3 设备身份）。
- 前置确认：现场是 DA 还是 UA（见 1.4）。

**S11 采集进程独立（G8）**
- 中期抽 `DAP.Collection` Worker（引用 Infrastructure，与 Web 共库）：Web 内嵌调度器以
  `ManagedDataScheduler:Enabled=false` 关闭；Web 发布重启不断采，采集端可独立扩容。

**S12 孪生接真实数据（G9）**
- `IRealtimeSampleProvider` 双实现：模拟器（默认）与采集样本实现（按工位↔点位映射取最新值），
  配置开关切换；映射表落 `business_tags_json` 或独立配置。

---

## 五、实施路线图

| 阶段 | 内容 | 依赖 | 产出 |
|------|------|------|------|
| 一（先做） | S1 执行器框架 → S2 HTTP 执行器 → S3 设备身份 | 无 | 非 Historian 类型首次真正可采 |
| 二 | S4 InfluxDB → S5 Modbus TCP → S6 MQTT | S1 | 目录 6 类型中 5 类可采（OPC 除外） |
| 三 | S7 告警 → S8 存储治理 → S9 对账 | 数据积累 | 运营可托管 |
| 四 | S10 OPC（DA/UA）→ S11 独立采集进程 → S12 孪生接真实 | 1.4 清单确认 | 全类型覆盖 |

每阶段完成后按仓库约定：`dotnet build DAP.slnx` 0 警告 + `dotnet test` 全绿 +
CHANGELOG 记当日小节 + 中文提交说明。

## 六、风险与对策

| 风险 | 对策 |
|------|------|
| OPC DA 仅 Windows 可运行 | 坚持独立代理进程形态；优先劝导现场走 OPC UA |
| 分区迁移需停写 | 新表双写窗口迁移，或低峰期短窗口；分区脚本先在测试库演练 |
| MQTT payload 无标准 | S6 实施前与设备侧书面约定报文；解析失败计数告警而非静默丢弃 |
| 设备令牌泄漏 | 仅创建时明文回显一次；支持即时吊销；按设备限流兜底 |
| 采集周期过密打爆上游 | 熔断+退避已有；新增按源并发上限与最小间隔校验 |
