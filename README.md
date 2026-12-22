# CDYC 数据采集平台 (Data Acquisition Platform)

## 项目简介

CDYC 数据采集平台是一个基于 **.NET 10** 构建的数据采集与监控系统。当前支持 GE Historian REST 定时采集，以及经授权的 HTTP 单条上报，并提供
Web（Blazor）与跨平台桌面（Avalonia）双终端展示方案。

系统支持离线部署，并在架构上考虑了分布式环境下的高可用性与负载均衡场景。

## 功能总览

| 模块       | 能力                                                                                                                            |
|------------|---------------------------------------------------------------------------------------------------------------------------------|
| 数据指标   | 钞纸班组能耗仪表板（四项原辅材料与能源指标）、历史指标（日/周/月）、班组横向对比、班组能耗报表（CSV 导出）、数字孪生视图        |
| 能源       | 园区级用能总览（介质 × 组织 × 用途 × 系统）、计量点台账、读数接入接口                                                           |
| 数据查看   | 按职能域查看实时采集数据、Web 点位历史分页、排班日历                                                                              |
| 业务配置   | 排班时间管理（Excel 导入与校验）                                                                                                |
| 平台管理   | 平台概览、采集服务器、节点配置、点位归属与多域共享、授权筛选、服务器状态查询、History API 与 MQTT 网络探测                       |
| 认证与权限 | 本地账号登录、域授权矩阵、页面等级与权限点、用户与角色、系统审计、部门管理员、LDAP/AD 同步、OIDC 统一登录、车间 IP 白名单免登录 |
| 桌面客户端 | Avalonia 只读客户端：能耗四页、实时采集数据、排班日历，与 Web 共用账号与接口契约                                                |

## 界面预览

以下截图用于展示功能入口，部分为早期版本。当前界面使用浅色 Material Design 2：品牌红用于顶栏和主操作，
琥珀用于强调，白色卡片以投影区分层次。组件样式以[设计规范](docs/DESIGN_SYSTEM.md)为准。

|                                                                                             |                                                                                           |
|---------------------------------------------------------------------------------------------|-------------------------------------------------------------------------------------------|
| ![能耗仪表板](docs/screenshots/dashboard.png)                                               | ![实时采集数据](docs/screenshots/collection-data.png)                                     |
| ![历史指标](docs/screenshots/energy-history.png)                                           | ![班组横向对比](docs/screenshots/energy-comparison.png)                                   |
| ![班组能耗报表](docs/screenshots/energy-report.png)                                       | ![排班时间管理](docs/screenshots/shift-schedules.png)                                     |
| ![排班日历](docs/screenshots/shift-calendar.png)                                           | ![平台概览](docs/screenshots/platform-overview.png)                                       |
| ![用户与角色](docs/screenshots/user-management.png)                                       | ![新建用户抽屉](docs/screenshots/user-management-dialog.png)                             |
| ![域与页面配置](docs/screenshots/domain-config.png)                                       | ![部门与授权](docs/screenshots/department-grants.png)                                     |
| ![点位配置](docs/screenshots/collection-points.png)                                       | ![系统审计](docs/screenshots/system-audit.png)                                             |

删除确认框里的「确认删除」是深酒红（错误色），与顶栏激活模块的亮红（品牌色）靠明度区分：

![删除确认](docs/screenshots/dialog-delete-confirm.png)

![登录页](docs/screenshots/login.png)

## 界面预览：钞纸机数字孪生

能耗仪表板页提供「数据看板 / 数字孪生」两个视图。孪生视图是一张等轴测的车间三维示意图：
地坪上按物料流向排开备浆（浆包、水力碎浆机、双盘磨、成浆池）、湿部（流浆箱、成形网案、压榨辊组）、
干部（烘缸组与烘罩、四辊压光、卷取与纸卷），纸幅从流浆箱唇口一路连到卷取，管线串联各段，
每个工位上方用虚线引线挂一块实时读数。视角固定，不提供旋转与缩放。

设备由三维坐标中的长方体与圆柱投影为 SVG（`Client/Components/IsoScene.cs`），离线可用。
数值当前为 5 秒节拍的确定性模拟数据（`Client/Components/PaperMachineSimulator.cs`），
接入真实工况后替换该模拟器即可。

![钞纸机数字孪生视图](docs/screenshots/digital-twin-papermachine.png)

## 界面预览：园区能源

顶栏「能源」是园区级板块，与钞纸的班组能耗并列：钞纸看工序（班组 × 四项指标 × 班次），
能源看经营（介质 × 组织 × 用途 × 系统）。同一份读数按四个维度打标，支持按用途看构成、
按组织看排名、按系统看分项。

![园区能源总览](docs/screenshots/park-energy-live.png)

切换统计期间为「本年」：

![园区能源总览（本年）](docs/screenshots/park-energy-year.png)

数据链路：

| 接口                                               | 用途                                                |
|----------------------------------------------------|-----------------------------------------------------|
| `GET /api/park-energy/overview?period=month\|year` | 总览快照：指标卡、当日负荷、一次能源构成、部门占比  |
| `GET /api/park-energy/dictionary`                  | 介质 / 用途 / 设备系统 / 组织节点，打标用           |
| `POST /api/park-energy/readings`                   | 外部能源平台批量推送读数，按「编码 + 抄见时刻」幂等 |
| `GET/POST/DELETE /api/park-energy/meters`          | 计量点台账维护                                      |

推送示例（累计表填示数，流量计填本区间用量，不是瞬时速率）：

```json
{
  "readings": [
    { "meterCode": "ELEC-PAPER", "readAt": "2026-11-14T20:00:00+08:00", "value": 2711000 },
    { "meterCode": "WATER-PARK", "readAt": "2026-11-14T20:00:00+08:00", "value": 131200 }
  ]
}
```

口径：综合能耗只汇总一次能源（电、水、蒸汽），按 GB/T 2589 当量值折标；累计表按期间首末示数差
计算用量，基线取期间起点之前最后一次抄见；压缩空气与空调制冷量作为分项，不重复计入。
介质缺折标系数（例如蒸汽按焓值取值）时实物量照常展示但不进总量，页面上会明确提示。
同一总分表树的园区总量与负荷只计最高层表，部门用量取末级分表，各级总分差额单列为损耗；
分表缺读数或超过上级表时提示异常，不将未知差额当作损耗。停用计量点不会移除其历史读数，
历史汇总仍按当前台账中的归属、倍率和总分表关系计算；台账变更会影响历史口径。

开发环境首次启动会自动灌入一套种子数据（11 块计量点、两个年度的读数），走与正式环境相同的
聚合链路，页面按实测口径渲染，台账与读数都能直接编辑。种子只在空库时执行一次，重灌需清空
`energy_readings` 与 `energy_meters` 后重启，开关为 `Energy:SeedDevData`。
台账、组织节点与折标系数在 `/park-energy/meters` 维护。

![能源计量点台账](docs/screenshots/park-energy-meters.png)

## 架构设计

项目遵循领域驱动设计（DDD）和整洁架构规范，以保证高内聚和低耦合。

- **合并部署单元**：将 WebApi 接口层与 Blazor Web 宿主合并部署，简化运维复杂度，避免跨域资源共享（CORS）问题。
- **混合持久化方案 (CQRS 思想)**：
    - **写入与复杂事务**：使用 **Entity Framework Core**（搭配 PostgreSQL）处理强一致性的复杂写入操作。
    - **只读与高性能查询**：使用 **Dapper** 编写原生 SQL，满足报表统计与高并发查询的性能要求。
- **双终端，一套接口契约**：Web 与桌面端共用 `DAP.Clients` 里的 API 契约与 HTTP 实现，差异只在凭据传递方式（浏览器自动带
  Cookie，桌面端持有 `CookieContainer`）。
- **分工明确**：Web 端是唯一的「管理与配置入口」；桌面端是只读数据查看与报表查询客户端，不承载配置、写入与权限管理。
- **离线与边缘计算支持**：Web 端静态资源本地化（无需外部 CDN），现场断网时页面仍可打开，数据请求由宿主给出中文错误提示。

## 项目结构

```text
├── DAP.Core.Domain                 # 核心层：领域实体、业务接口规范
├── DAP.Core.Shared                 # 核心层：共享数据契约 (Contracts / DTOs)
├── DAP.Clients                     # 共享 API 客户端：业务契约 + HTTP 实现 + 认证（Web 与桌面共用）
├── DAP.Infrastructure              # 基础设施：PGSQL 数据库访问（EF Core 写入 + Dapper 只读）与 EF Core 迁移
├── DAP.Proxies.OpcDaProxy          # 代理服务：OPC DA 采集代理 Worker
├── DAP.Presentation.BlazorWeb      # 展示层：Blazor Web 服务端与 API 宿主 (Endpoints)
├── DAP.Presentation.BlazorWeb.Client # 展示层：Blazor WebAssembly 客户端
├── DAP.Presentation.AvaloniaApp    # 展示层：基于 Avalonia 12 的跨平台桌面应用（只读数据查看与报表）
│   ├── Themes/                     # 统一品牌色板（DapPalette.axaml）与 Semi 主题覆盖
│   ├── Navigation/                 # 顶栏模块 → 抽屉分组 → 页面的导航目录与页面工厂
│   └── Controls/                   # 自绘折线 / 柱状图控件（颜色取自色板）
├── DAP.Tests.UnitTests             # 测试：领域与基础设施单元测试
├── docs/DESIGN_SYSTEM.md           # 设计规范（强制）
└── AGENTS.md                       # AI 协作约束
```

## 技术栈

- **基础框架**: .NET 10.0
- **Web UI**: Blazor WebAssembly / Server，全部页面统一采用 [MudBlazor](https://mudblazor.com/) 9.12 组件库（Material
  Design 设计体系），抽屉与对话框均使用官方 `MudDialog`，间距与断点直接使用 MudBlazor 内置的 `pa-*` / `mt-*` 工具类；未引入
  Tailwind 等第三方 CSS 框架，全局样式由 `wwwroot/app.css` 的 CSS 变量驱动。
- **桌面 UI**: Avalonia
  12.1，采用 [CommunityToolkit.Mvvm](https://learn.microsoft.com/en-us/dotnet/communitytoolkit/mvvm/)
  ，结合 [Semi.Avalonia](https://semi.design/) 与 [Irihi.Ursa](https://irihi.tech/) 主题。
- **数据库**: PostgreSQL 17 (Npgsql)
- **ORM**: EF Core 10.0, Dapper 2.1
- **架构模式**: Clean Architecture, Minimal APIs

## 设计规范

全项目 UI 采用浅色 **Material Design 2**。品牌红用于顶栏、主按钮和控件选中态，琥珀用于强调，
次操作为深灰蓝描边，危险操作为深酒红。Web 端与桌面端共用同一套品牌色板。

| 文档                                             | 用途                                                         |
|--------------------------------------------------|--------------------------------------------------------------|
| [`docs/DESIGN_SYSTEM.md`](docs/DESIGN_SYSTEM.md) | 强制设计规范：色板定义、语义映射、组件规范、新增页面检查清单 |
| [`AGENTS.md`](AGENTS.md)                         | AI 协作约束，改动 UI 前必读                                  |

色板权威来源：

- Web：`DAP.Presentation.BlazorWeb/wwwroot/app.css` 的 `:root` 变量
- 桌面：`DAP.Presentation.AvaloniaApp/Themes/DapPalette.axaml`

**核心约定**：项目使用 Primary / Secondary / Tertiary / Success / Warning / Error / Info 七色封闭体系，每色分 Base /
On / Strong / Soft / Tint 五档。白色卡片不铺底纹或色条，数值与标题使用近黑文字，卡片强调色用于图标、徽章和图表。
Web 端通过 `.platform-accent-*` 修饰类切换配色，桌面端通过
`{DynamicResource Dap*Brush}` 取色，页面中不得硬编码十六进制色值；Web 端设计风格调整须同步到桌面端。

## 本地运行指南

1. **环境准备**
    - 安装 [.NET 10.0 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
    - 安装 Node.js 22+ 与 npm（仅运行 Playwright 浏览器用例时需要；构建不依赖前端工具链）
    - 准备 PostgreSQL 与 Redis 服务环境
2. **编译解决方案**
   ```bash
   dotnet build DAP.slnx
   ```
3. **启动 Web 平台服务**
   ```bash
   # 将启动 Blazor Web 与内置 API
   dotnet run --project DAP.Presentation.BlazorWeb/DAP.Presentation.BlazorWeb.csproj
   ```
4. **启动 Avalonia 桌面客户端**
   ```bash
   dotnet run --project DAP.Presentation.AvaloniaApp/DAP.Presentation.AvaloniaApp.csproj
   ```

## 桌面客户端（只读）

桌面端定位是现场看数与出报表。它连同一套 API（`appsettings.json` 的 `Api:BaseUrl`，默认
`http://localhost:5067/`），用同一份账号登录，登录成功后由进程内的 `CookieContainer` 持有会话，关闭客户端即失效。

| 模块     | 页面         | 说明                                                                                                             |
|----------|--------------|------------------------------------------------------------------------------------------------------------------|
| 数据指标 | 能耗仪表板   | 当前班组四项指标、趋势图、透视明细，可选 3/7/14/30 天与手动指定班组                                              |
| 数据指标 | 历史指标     | 按日 / 周 / 月查看单项趋势与明细                                                                                 |
| 数据指标 | 班组横向对比 | 同口径下各班组消耗对比，标出最高与最低                                                                           |
| 数据指标 | 班组能耗报表 | 区间汇总 + 明细，可导出 CSV（UTF-8 BOM，Excel 直接打开不乱码）                                                   |
| 数据查看 | 实时采集数据 | 最新入库的采集记录，可选 50 / 100 / 200 / 500 条；刷新频率 30 秒 / 1 / 3 / 5 分钟（默认 1 分钟），可关闭自动刷新 |
| 数据查看 | 排班日历     | 每日在岗与轮休班组，可翻月与回到本月                                                                             |

桌面端不包含采集点清单、后台数据节点、采集服务器、服务器状态、排班导入、域与页面配置、账号与角色管理、审计日志等配置与写操作入口，这些能力集中在
Web 端。

实现约定：

- 页面一律继承 `PageViewModelBase`（统一 loading / 错误文案 / 刷新命令）。默认只在首次进入时拉取，切页不重复请求；需要「切回即刷新」或定时轮询的页面重写
  `OnActivatedAsync` / `OnDeactivated`，外壳在切页与登出时调用。
- 定时刷新有两处实现：实时采集数据自行重写钩子（刷新频率 30 秒 / 1 / 3 / 5 分钟，默认 1 分钟并默认开启）；四个能耗页统一继承
  `AutoRefreshPageViewModelBase`（同一组档位，默认关闭，页头「数据截至 HH:mm:ss」随每次成功加载推进）。排班日历不做自动刷新。
- Web 端对应能力在 `Client/Common/PlatformAutoRefresh.razor`：开关、频率与倒计时放在页头第二行，到点回调页面自己的静默刷新，循环在
  `DisposeAsync` 里取消。能耗四页与 `/collection-data` 共用它。
- 导航目录 `Navigation/DesktopNavigationCatalog.cs` 是菜单唯一数据源；新增页面要在目录里登记，守卫测试
  `Avalonia_Page_ViewModels_Should_Be_Registered_In_Navigation_Catalog` 会校验。
- 图表是自绘控件（`Controls/LineTrendChart.cs`、`BarCompareChart.cs`），颜色从色板资源解析，不硬编码色值。

## 登录与初始账号

平台所有页面都需要登录，未登录访问任意地址会被拦到 `/login`，登录后回到原地址。会话是服务端 Cookie（`HttpOnly` +
`SameSite=Lax`，滑动 8 小时 / 绝对 12 小时），浏览器端不保存令牌。

- 首次启动时，若库中没有任何启用状态的超级管理员，会按 `appsettings.json` 的 `Auth:BootstrapAdmin` 创建一个（默认
  `admin / Admin@123456`），并置为首次登录强制改密。
- 库中已有超级管理员时该配置被忽略，改密后的密码不会被配置覆盖。
- 生产环境使用默认密码创建超管会拒绝启动，用环境变量覆盖：
  ```bash
  Auth__BootstrapAdmin__Password='换成强口令'
  ```
- 连续输错 5 次锁定 15 分钟（`Auth:Lockout`）。超管全局唯一，启动自检发现数量不为 1 会拒绝启动。
- 授权模型为三层收窄（职能域 → 页面等级 → 权限点）。P0–P4 均已落地：登录认证、域授权矩阵（
  `/department-grants`）、页面等级与域配置（`/domain-config`）、配置类写操作审计（`audit_logs`）、领域服务授权装饰器、车间终端 IP
  白名单免登录（`Auth:Board`，默认关闭）、用户与角色（`/user-management`）、系统审计（`/system-audit`）、部门管理员（
  `Auth:DepartmentAdmin`，默认关闭）、LDAP / AD 对接与目录同步（`Auth:Ldap`）、OIDC 统一登录（`Auth:Oidc`）。
- 账号与角色：账号必须对应员工个人，不得为班组设共享账号。角色变更与启停通常在该用户下次登录时生效；能源写操作会额外回查当前授权，撤权立即阻止写入。超管全局唯一，更换只能走「移交超管」，移交后当前会话自动登出。
- 部门管理员（`Auth:DepartmentAdmin:Enabled=true`，默认关闭）只能管本部门账号、只能授予「普通用户 /
  技术人员」，跨部门调动与移交超管只对超管开放；越权尝试写入审计（`result=failed`）。
- 审计记录配置类写操作（排班、能源、采集配置、域与页面、部门授权、账号与角色）和能源读数写入，不记查询与登录；默认保留 180
  天，由后台任务分批清理（`Auth:Audit`）。
- 车间公用电脑按 IP 白名单免登录：`Auth:Board:Enabled=true` 且客户端 IP 命中 `IpWhitelist`
  （单机地址）时自动签发只读会话，只能查看数据指标下的查看类页面；写操作与平台管理一律拒绝。

## 域账号与统一登录（可选）

两条外部身份通道都默认关闭，配置不完整会在启动时一次性列出全部错误。

**LDAP / AD**（`Auth:Ldap`）：

```jsonc
{
  "Auth": {
    "Ldap": {
      "Enabled": true,
      "Host": "dc01.cdyc.local",
      "Port": 636,
      "TransportSecurity": "Ssl",        // None 只允许回环地址，生产必须 Ssl 或 StartTls
      "BindDn": "cn=svc-dap,ou=service,dc=cdyc,dc=local",
      "BindPassword": "换成实际口令",
      "BaseDn": "dc=cdyc,dc=local",
      "UserFilter": "(sAMAccountName={0})",
      "LoginAttribute": "sAMAccountName",
      "UniqueIdAttribute": "objectGUID",
      "DisplayNameAttribute": "displayName",
      "DepartmentAttribute": "department", // 值为 departments.external_code
      "SyncFilter": "(objectClass=user)",
      "SyncIntervalMinutes": 60           // 0 = 只在手工触发时同步
    }
  }
}
```

- 平台不保存域账号密码：登录时用用户输入的密码回目录校验一次，改密页对该类账号提示「密码由目录统一管理」。
- 同步只更新姓名、邮箱、部门、启停，不覆盖手工分配的角色；目录中消失的账号只停用不删除；目录返回 0 条时整轮作废。
- 部门按 `departments.external_code` 匹配，匹配不到不自动建部门，进入「用户与角色」页底部的待处理表，由超管补登记后下次同步自动归属。

**OIDC**（`Auth:Oidc`，授权码 + PKCE）：

```jsonc
{
  "Auth": {
    "Oidc": {
      "Enabled": true,
      "Providers": [
        {
          "Code": "corp",                          // 回调路径的一部分：/api/auth/oidc/corp/callback
          "DisplayName": "集团统一登录",
          "Authority": "https://login.cdyc.com",
          "ClientId": "dap-web",
          "ClientSecret": "换成实际口令",
          "NameClaim": "name",
          "EmailClaim": "email",
          "UserNameClaim": "preferred_username",
          "DepartmentClaims": ["department"]
        }
      ]
    }
  }
}
```

- 唯一键只用 `sub`，不用邮箱或 `preferred_username`。
- 新增第二家 IdP 只需加一段 `Providers`，claim 名、部门前缀、默认角色全部可配。
- 多值部门 claim（如 `groups`）配 `DepartmentPrefix` 后按前缀挑选。

## 生产部署要点

会话稳定工作需要确认以下四项：

| 项                                      | 默认值                              | 不配置的后果                                                                          |
|-----------------------------------------|-------------------------------------|---------------------------------------------------------------------------------------|
| `Auth:DataProtection:KeyPath`           | 内容根目录下 `data-protection-keys` | 重新部署/换容器后密钥丢失，所有人同时掉线；多实例各有一把钥匙，用户在两台之间反复被踢 |
| HTTPS（Kestrel 证书或反向代理终止 TLS） | 非 Development 强制 Secure Cookie   | 纯 HTTP 部署时浏览器不回传会话 Cookie，表现为「登录成功后又回到登录页」               |
| `Auth:ForwardedHeaders`（有反向代理时） | 关闭                                | 客户端 IP 全是代理地址：车间 IP 白名单失效、限流全站共用一个桶                        |
| `Auth:Audit:RetentionDays`              | 180                                 | 不配也有默认值；设为 0 表示不清理                                                     |

密钥目录必须挂持久卷并排除在版本库之外（`.gitignore` 已排除 `**/data-protection-keys/`）。
同一把密钥还用于采集服务器凭据的落库加密（Historian 的 `ClientSecret`、设备密码等，密文带 `dp:v1:`
前缀），备份时必须与数据库一起保留；无前缀的历史值按明文使用，下一次在界面上保存时自动升级为密文。
备份和恢复时应保护密钥文件权限及加密材料，在隔离环境恢复数据库与完整密钥环，用原应用名验证凭据可解密；
数据库和密钥分别保管，按现场约定的恢复点、周期与保留期定期演练。

```jsonc
{
  "Auth": {
    "DataProtection": { "KeyPath": "/var/lib/dap/keys" },
    "Cookie": { "RequireHttps": true },      // 仅物理隔离内网且无法上 TLS 时才设 false
    "ForwardedHeaders": {                     // 有反向代理时才启用，且必须列地址
      "Enabled": true,
      "KnownProxies": ["10.0.0.5"],
      "ForwardLimit": 1
    }
  }
}
```

登录与改密按客户端 IP 限流 20 次/分钟（`PlatformRateLimiting`），超限返回 429；单账号仍受「连续 5 次失败锁定 15
分钟」约束。变更类请求另有同源校验（`Origin`/`Referer`），跨站提交直接 403。

## 点位授权核对

超级管理员在 **平台管理 → 采集配置 → 采集点管理** 中设置一个归属域，并可多选额外共享域。业务账号必须同时获得
职能域访问权限，该域也必须在点位的归属或共享范围内，才能读取实时或历史数据。共享只授予读取权限，不复制样本，也不授予编辑权限。

该页汇总采集点和采集配置，按绑定 ID 关联；独立点位及未绑定配置不会隐藏。点击编码或数据标识可查看详情。
绑定后编码、名称、协议和地址由采集配置维护；点位和采集配置的启用状态分别控制。新增采集配置使用已有独立点位的
编码时会绑定该点位，并用配置中的名称、协议及地址更新点位；其启用状态和职能域授权保持不变。
旧 `/managed-data-definitions` 地址和页面授权登记保留；统一入口可见时不再重复显示旧菜单。

| 列表筛选 | 匹配规则 |
|----------|----------|
| 归属域 | 只匹配点位的归属配置，不把共享计为归属 |
| 共享给 | 只匹配显式共享配置，不把默认可读的归属计为共享 |
| 仅无可见域 | 归属和共享均未指向任何已启用业务域，包括没有配置域、或只配置了已停用域的点位 |
| 通信状态 | 按在线、离线、停用或未知筛选点位 |

筛选条件可组合，查询和清空都会回到第一页。「仅无可见域」是按点位配置核对，不是指定账号的权限模拟；
停用采集不会撤销历史读取权限。例如，把归属钞纸的点位共享给能源后，可以分别用「归属域：钞纸」
和「共享给：能源」找到同一点位，再用两个业务账号验证实时和历史。印钞未获共享时不应看到该点位。

**页面提示**：实时查询成功但没有可展示的记录时，页面会提示核对授权和入库，不枚举未授权点位。查询被拒绝时，
实时页会清除上次显示的读数，历史区会隐藏点位名称、记录和总数；有权查询但所选日期没有记录时，提示调整日期。
Web 和桌面端默认显示每个点位、每个指标的最新值，也可切换到「最近流水」。两种视图都先校验域授权，再应用返回条数上限。
「数据陈旧」按源时间计算：绑定节点默认超过其采集周期的 3 倍（最少 60 秒），未绑定节点默认超过 15 分钟。
通信状态、最后一次有效通信时间、该样本首次入库时间独立显示；重传旧值可更新通信时间，但不会刷新源时间或首次入库时间。
旧记录缺少入库时间时显示「未记录」，不以部署时间回填。
平台管理的节点详情趋势只读取已入库样本：未绑定、未入库、仅一条记录分别提示，不画零值曲线。
园区能耗图表仍使用独立仪表读数，不受单个采集点共享配置影响。

## 外部服务器配置与数据库迁移

- `TrackHistorianProgressAndProtectDomainReferences` 增加原始窗口进度、有效通信和入库时间，并保护域引用。
  删除域必须先清理点位归属和共享，系统会显示受影响数量及最多 5 个点位编码；数据库外键会阻挡并发新增引用后的删除。
- `LinkManagedNodesToCollectionPoints` 为未归档且编码完全匹配的节点回填点位 ID，不改历史样本或共享授权。
  升级时先停止旧版本采集实例，执行迁移后检查 `managed_data_definitions` 中 `deleted_at IS NULL AND collection_point_id IS NULL`
  的记录。未匹配节点不会按编码退回采集；核对旧点位后处理，确认无需接回原历史时可重新保存节点以创建新点位。
  节点详情、采集入库及失败状态按点位 ID 定位；外部上报接口仍使用点位编码。
- `ProtectCollectionPointHistory` 将样本到点位的外键改为禁止级联删除，不改写现有样本。仍关联采集节点或已有历史的点位不能删除；
  暂停采集请停用点位。节点保存不再覆盖已有点位的名称、启停和域共享；关联点位改编码仍从节点配置操作。
- `AssignCollectionPointsToBusinessDomains` 为采集点增加「归属职能域」。迁移不会根据历史部门名称猜测归属；
  没有归属、也未共享的点位仅超级管理员可见。
- `ShareCollectionPointsAcrossDomains` 保留已有归属，不会自动开放其他域。可见范围是归属域与额外共享域的并集，
  也可不设归属、仅配置共享。具体操作见[点位授权核对](#点位授权核对)。
  调整后对**全部历史及后续记录**生效。共享只允许读取，不复制样本、不授予配置权限，也不影响采集写入。
- Web 与桌面实时列表只返回账号当前获准且启用的业务域数据。`GET /api/collection-data?domain=banknote-paper`
  可进一步收窄到指定域；越域查询返回 `403`，省略参数则汇总可见域。车间只读会话仅可查看钞纸域；
  超级管理员不指定域时可以核对所有记录（包括未分配）。`平台概览`的全局统计与样本仅向超级管理员开放。
  Web 在钞纸、印钞、能源各自的「采集运行」下提供实时入口，每个入口只读对应域。实时记录的「历史」操作
  默认打开该样本当天的点位历史；日期按北京时间，包含结束日，最多 31 天，每页 50 条。
  共享客户端也可调用 `GET /api/collection-data/history`，传入 `pointId`、带时区的 `from`/`to`
  （起点包含、终点不包含），以及可选 `page` 和 `domain`，每次分页都会重新核对该点位的实际可见范围。
- 外部 API 与数采服务器统一保存于 PostgreSQL 的 `server_connections` 表；地址、认证信息和 Mock 开关保存在服务器配置 JSON
  中，不依赖 `appsettings.json` 中的固定服务器地址。
- 保存后台数据定义时，平台会按“采集方式 + 连接地址”自动登记缺失服务器，并将节点绑定到对应服务器；已登记服务器的连接配置作为共享主数据，不会被任一节点覆盖。
- GE Historian 手工采集和定时入库都要求节点绑定已启用的服务器。不满足条件时停止该节点的读取，不回退到其他服务器。
  入库只接受已登记且启用的点位；样本必须有源时间，按“点位 + 指标名称 + 源时间”去重，同键重传保留首次写入的样本。
  `CurrentValue` 是快照，`CurrentValueAndRaw` 是快照失败后的原始值回退，两者都不保证完整性。需要连续历史的点位请选择 `Raw`。
- HTTP API 节点已支持按注册执行器定时读取单值快照。节点 `apiPath` 是相对服务器的路径，
  可包含 `{identifier}`；服务器配置 `responseValuePath` 和 `responseTimestampPath` 使用点分隔的
  JSON 路径（数组下标用数字），源时间须为包含时区的字符串。调试可不配置时间，但入库必须配置；
  GET/POST、Bearer 和 `X-Api-Key` 沿用服务器配置，响应上限 1 MiB，不跟随重定向。
  HTTP 快照不提供历史分页和断线补采，接口格式与真实设备仍须现场验证。
- 数据库迁移已于 2026-12-22 压缩为单一初始迁移 `20261222064510_InitialCreate`（基于当前实体模型，
  含 `collection_alert_events` 等全部 25 张表；历史回填类迁移随压缩移除）。全新部署可直接执行：
  ```bash
  dotnet ef database update \
    --project DAP.Infrastructure/DAP.Infrastructure.csproj \
    --startup-project DAP.Presentation.BlazorWeb/DAP.Presentation.BlazorWeb.csproj
  ```
- 也可使用 SQL 脚本部署：先执行 [`docs/sql/01_schema.sql`](docs/sql/01_schema.sql) 全量建库
  （幂等，可重复执行，与初始迁移等价），再执行 [`docs/sql/02_seed.sql`](docs/sql/02_seed.sql)
  基础种子（职能域、权限点、内置角色与授权、能源字典；全部 `ON CONFLICT DO NOTHING`）。
  admin 用户、角色授权对账、大屏卡片与能源字典增量由应用启动时的 `AuthDataInitializer` /
  `ScreenHubCardInitializer` / `EnergyDictionaryInitializer` 自动补齐。部署后可用
  [`docs/sql/03_verify.sql`](docs/sql/03_verify.sql) 核验；核验脚本包含需人工判断的查询，
  不会替代应用启动与业务验收。
- 压缩前已应用旧迁移（`20260917031558_InitialCreate` … `20261222044520_AddCollectionAlertEvents`）
  的存量库，表结构已与当前模型一致，无须重建：先备份，再把迁移历史表对齐为单条
  `InitialCreate` 记录即可继续使用 `dotnet ef database update`：
  ```sql
  BEGIN;
  DELETE FROM "__EFMigrationsHistory";
  INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
  VALUES ('20261222064510_InitialCreate', '10.0.14');
  COMMIT;
  ```
  操作前请在隔离库演练；若历史表缺少旧记录或表结构落后于 19 迁移版本，请先用压缩前的
  迁移链补齐，再做上述对齐。

## Historian 补采与运行监控

- `Raw` 节点首次启动从最近 1 小时开始。每次最多同步 `ManagedDataScheduler:RawWindowMinutes` 分钟（默认 60，范围 1–60），
  窗口终点比当前时间晚到 5 秒才纳入查询；相邻窗口重读交界时间点，以唯一键去重。每页请求 100 条，必须读到可识别的空页才推进窗口。
  页面失败、样本时间无效、配置变更或超出分页上限时不推进；重试可以安全回放已经写入的页。高频源触及分页上限时应调小窗口，
  并核对现场分页行为。更换源地址、点位标识或查询模式会重新建立进度。当前方案不会自动回扫已完成窗口里的迟到或修订数据，
  也不会补采首次启用前更早的历史。
- 断线恢复后，仍有窗口积压的节点按扫描频率继续补采，每轮每节点最多一个窗口；无积压时恢复节点配置的采集周期。
  失败指数退避，最长 15 分钟。不同采集源可用 `ManagedDataScheduler:MaxConcurrentSources` 并行（默认 1，范围 1–8），
  同一来源仍串行。`ManagedDataScheduler:ExecutionTimeoutSeconds` 限制单次调度执行时间（默认 120 秒，范围 10–600 秒）。
- `/metrics` 输出 `platform_collection_raw_samples_inserted_total`、
  `platform_collection_raw_window_lag_seconds`、`platform_collection_dispatch_delay_seconds`、
  `platform_collection_execution_duration_seconds`、`platform_collection_executions_total` 等指标。
  原始窗口滞后是**成功完成窗口时**的观测，不反映失败节点当前积压；样本计数按成功写入的页累计。
  多实例指标独立，进程重启后重置。
- `PlatformAlerts:Enabled` 默认关闭。配置 Webhook 并启用后，除了离线规则，还评估已启用并绑定
  已启用服务器的 Historian 和 HTTP 节点：从未成功通信、源数据陈旧，以及 Historian 的 Raw 游标积压。
  首次通信及陈旧的观察期为采集周期的 3 倍且至少 60 秒；`PlatformAlerts:RawBacklogMinutes`
  默认 30 分钟。配置修改会重新开始观察期；停用或解除绑定不会发送恢复通知。
  事件、确认和通知尝试持久化于 `collection_alert_events`；失败按 `CooldownMinutes` 重试，
  未确认的持续告警按该周期提醒，确认后停止重复提醒。评估使用 PostgreSQL 咨询锁协调实例；
  接收端必须容忍进程在通知成功后、状态保存前崩溃导致的重复投递。通知失败不会阻断采集。
- 平台超级管理员可使用 `GET /api/alerts/events?page=1&active=true` 分页查看事件、
  `POST /api/alerts/events/{id}/acknowledge` 确认未关闭事件；确认写入操作审计。
  事件默认不自动删除；阈值规则和事件管理页面尚未实现。
- 平台超级管理员可通过 `GET /api/collection-data/reconciliation` 指定 `definitionId`、`from`、
  `to` 和可选 `domain` 做只读 Historian 对账，单次最多一小时，窗口左闭右开。
  报告缺失、多出、数值差异和源端重复时间；必须读到有效空页，否则不返回完整结果。
  对账不改变进度，且数据库和上游不是同一时间快照，不比较质量码或证明源端历史完整；
  迟到数据和并发写入可能造成差异，当前不持久保存结果或自动执行。
- 试运行时对少量 `Raw` 点位按同一源时间窗逐样本核对时间与数值；模拟中断后核对进度、
  重跑去重和多域可见性，不能仅凭条数一致判定数据完整。
- PostgreSQL 集成测试需单独准备本机隔离数据库 `daptest`，配置 `DAP_TEST_POSTGRES` 后运行
  `dotnet test DAP.Tests.UnitTests`；测试创建并删除专属临时 schema。未配置时 PostgreSQL
  集成用例会标记为跳过，不代表实库验证通过。不要使用生产数据库运行测试。
- 容量按实测新增样本量和索引体积估算，不按调度次数估算。监控 `pg_total_relation_size('collection_data_records')`、
  数据卷余量、日增样本和历史查询延迟；按业务留存期限决定何时分区、归档或清理。本版本不启用自动删除样本。
  超级管理员可调用 `GET /api/collection-data/storage-capacity` 获取只读表和索引体积及统计估算行数；
  行数并非精确计数，统计信息的更新时间应与结果一起参考。
- Modbus TCP：先在「采集服务器配置」填写 `tcp://主机:端口`，再在「采集点管理」新增采集配置。
  节点填写编码、名称、服务器、单位、部门、工序、类别和寄存器地址；默认从站 1、功能码 3
  （保持寄存器）、`UInt16`、高字在前、比例系数 1。根据设备手册调整这些参数；
  功能码 4 读取输入寄存器。地址支持零起始地址及保持寄存器的 40001 至 49999 写法，
  后者按 40001 对应零地址处理；多寄存器字序仅支持高字在前或整字反序，字内始终高字节在前。
  节点连接测试实际读取寄存器，服务器测试仅验证 TCP 端口；采样时间为平台读取完成时间，
  无法从寄存器恢复设备源时间或断线历史。RTU 串口尚未实现。
- MQTT：服务器地址使用 `mqtt://主机:端口` 或使用 TLS 的 `mqtts://主机:端口`，
  可配置账号密码；节点标识填写不含通配符的完整 Topic。默认按 JSON `value` 和 `timestamp`
  路径解析，路径可在服务器配置中调整，时间必须是含时区的 ISO 8601 字符串，例如
  `{"value":12.5,"timestamp":"2026-12-22T12:00:00Z"}`。每个节点只读取一个数值；QoS
  默认 0，保留消息默认不接收。订阅由 `ManagedDataScheduler:Enabled` 控制，配置变更约 10 秒内
  生效，连接中断后重试；使用非持久会话，重启、断线或入库失败时消息可能丢失，也没有历史补采。
  多实例各自订阅，重复消息按点位、指标和源时间首写去重，但不构成高可用或无损保证。
  MQTT 节点测试验证握手、认证与主题订阅，不保证消息格式或设备正在发送。
- MQTT Broker 应为平台分配独立、可吊销的只读订阅账号，并限制其 Topic 范围；
  设备发布也应使用独立身份及最小权限。现有 `/api/collection-data/ingest` 仍为后台管理入口，
  不给设备使用人员凭据。InfluxDB 和 OPC DA 尚未接入采集运行时。园区能源仍使用独立仪表读数，
  接入前需明确点位映射、单位转换与派生数据可见范围。

## 提交与更新日志约定

- 所有 Git 提交说明统一使用中文。
- 每次准备提交代码前，必须同步更新仓库根目录下的 `CHANGELOG.md`。以年月日为标题，内容为本次提交的变更内容。变更描述应简洁清晰，优先说明“改了什么”和“影响哪里”。
- 提交内容与更新日志应保持一致。
