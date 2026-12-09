namespace DAP.Core.Domain.Entities;

/// <summary>
/// 表示服务端保存的采集点配置。
/// </summary>
public sealed class CollectionPoint
{
    public DateTimeOffset? LastSuccessfulCommunicationAt { get; set; }

    /// <summary>
    /// 获取或设置采集点标识。
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    /// 获取或设置采集点编码。
    /// </summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>
    /// 获取或设置采集点名称。
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// 获取或设置采集协议。
    /// </summary>
    public string Protocol { get; set; } = string.Empty;

    /// <summary>
    /// 获取或设置采集端点或地址。
    /// </summary>
    public string Endpoint { get; set; } = string.Empty;

    /// <summary>
    /// 获取或设置是否启用。
    /// </summary>
    public bool IsEnabled { get; set; }

    /// <summary>
    /// 获取或设置通信状态。
    /// </summary>
    public string CommunicationStatus { get; set; } = "未知";

    /// <summary>
    /// 获取或设置配置来源。
    /// </summary>
    public string Source { get; set; } = "Server";

    /// <summary>
    /// 获取或设置最近一次错误信息。
    /// </summary>
    public string? LastError { get; set; }

    /// <summary>归属职能域，独立于额外共享列表。</summary>
    public Guid? OwnerDomainId { get; set; }

    public BusinessDomain? OwnerDomain { get; set; }

    public ICollection<CollectionPointDomainShare> DomainShares { get; set; } = [];

    /// <summary>
    /// 获取或设置最后更新时间。
    /// </summary>
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>
    /// 获取或设置采集数据记录集合。
    /// </summary>
    public ICollection<CollectionDataRecord> Records { get; set; } = [];
}

/// <summary>
/// 额外授予某业务域读取采集点数据的权限。
/// </summary>
public sealed class CollectionPointDomainShare
{
    public Guid CollectionPointId { get; set; }
    public Guid DomainId { get; set; }
}

/// <summary>
/// 表示单条采集数据。
/// </summary>
public sealed class CollectionDataRecord
{
    public DateTimeOffset? InsertedAt { get; set; }

    /// <summary>
    /// 获取或设置数据标识。
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    /// 获取或设置采集点标识。
    /// </summary>
    public Guid CollectionPointId { get; set; }

    /// <summary>
    /// 获取或设置指标名称。
    /// </summary>
    public string MetricName { get; set; } = string.Empty;

    /// <summary>
    /// 获取或设置指标值。
    /// </summary>
    public decimal Value { get; set; }

    /// <summary>
    /// 获取或设置单位。
    /// </summary>
    public string Unit { get; set; } = string.Empty;

    /// <summary>
    /// 获取或设置采集时间。
    /// </summary>
    public DateTimeOffset CollectedAt { get; set; }

    /// <summary>
    /// 获取或设置所属采集点。
    /// </summary>
    public CollectionPoint? CollectionPoint { get; set; }
}

/// <summary>
/// 表示后台维护的数据定义。
/// </summary>
public sealed class ManagedDataDefinition
{
    /// <summary>
    /// 获取或设置数据定义标识。
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    /// 获取或设置数据编码。
    /// </summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>
    /// 获取或设置数据名称。
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// 获取或设置采集方式。
    /// </summary>
    public string AcquisitionType { get; set; } = string.Empty;

    /// <summary>
    /// 获取或设置连接地址或来源地址。
    /// </summary>
    public string ConnectionAddress { get; set; } = string.Empty;

    /// <summary>
    /// 获取或设置关联的外部服务器标识。
    /// </summary>
    public Guid? ServerConnectionId { get; set; }

    public Guid? CollectionPointId { get; set; }

    public CollectionPoint? CollectionPoint { get; set; }

    /// <summary>已完整采集的 Historian 原始数据窗口终点。</summary>
    public DateTimeOffset? HistorianReadThrough { get; set; }

    /// <summary>
    /// 获取或设置数据标识。
    /// </summary>
    public string Identifier { get; set; } = string.Empty;

    /// <summary>
    /// 获取或设置归属部门。
    /// </summary>
    public string Department { get; set; } = string.Empty;

    /// <summary>
    /// 获取或设置工序编码。
    /// </summary>
    public string ProcessCode { get; set; } = string.Empty;

    /// <summary>
    /// 获取或设置数据类别。
    /// </summary>
    public string DataCategory { get; set; } = string.Empty;

    /// <summary>
    /// 获取或设置计量单位。
    /// </summary>
    public string Unit { get; set; } = string.Empty;

    /// <summary>
    /// 获取或设置补充说明。
    /// </summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// 获取或设置协议配置 JSON。
    /// </summary>
    public string ConfigurationJson { get; set; } = "{}";

    /// <summary>
    /// 获取或设置业务标识 JSON。
    /// </summary>
    public string BusinessTagsJson { get; set; } = "{}";

    /// <summary>
    /// 获取或设置采集频次，单位为秒。
    /// </summary>
    public int CollectionIntervalSeconds { get; set; } = 300;

    /// <summary>
    /// 获取或设置是否启用。
    /// </summary>
    public bool IsEnabled { get; set; }

    /// <summary>
    /// 获取或设置软删除时间；非空表示节点已归档，不再参与查询与采集。
    /// </summary>
    public DateTimeOffset? DeletedAt { get; set; }

    /// <summary>
    /// 获取或设置最后更新时间。
    /// </summary>
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>
    /// 获取或设置关联的外部服务器。
    /// </summary>
    public ServerConnection? ServerConnection { get; set; }
}

/// <summary>
/// 表示独立维护的外部 API 或数采服务器配置。
/// </summary>
public sealed class ServerConnection
{
    /// <summary>
    /// 获取或设置服务器标识。
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    /// 获取或设置服务器编码。
    /// </summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>
    /// 获取或设置服务器显示名称。
    /// </summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>
    /// 获取或设置采集方式或 API 类型。
    /// </summary>
    public string AcquisitionType { get; set; } = string.Empty;

    /// <summary>
    /// 获取或设置服务器基础地址。
    /// </summary>
    public string Address { get; set; } = string.Empty;

    /// <summary>
    /// 获取或设置补充说明。
    /// </summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// 获取或设置认证、接口路径等连接配置 JSON。
    /// </summary>
    public string ConfigurationJson { get; set; } = "{}";

    /// <summary>
    /// 获取或设置是否启用。
    /// </summary>
    public bool IsEnabled { get; set; }

    /// <summary>
    /// 获取或设置最近一次连通性测试状态，例如成功、失败、未测试。
    /// </summary>
    public string LastProbeStatus { get; set; } = "未测试";

    /// <summary>
    /// 获取或设置最近一次测试的说明。
    /// </summary>
    public string? LastProbeMessage { get; set; }

    /// <summary>
    /// 获取或设置最近一次测试时间。
    /// </summary>
    public DateTimeOffset? LastProbedAt { get; set; }

    /// <summary>
    /// 获取或设置创建时间。
    /// </summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>
    /// 获取或设置最后更新时间。
    /// </summary>
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>
    /// 获取或设置关联的数据定义集合。
    /// </summary>
    public ICollection<ManagedDataDefinition> DataDefinitions { get; set; } = [];
}

/// <summary>
/// 表示大屏导航枢纽页（根路由）上的一张跳转卡片。
///
/// 管理员在「域与页面配置」页维护卡片的标题、说明、目标路由、图标与主色，
/// 根路由页按排序渲染启用中的卡片。种子内容由 <c>ScreenHubCatalog.DefaultCards</c> 提供。
/// </summary>
public sealed class ScreenHubCard
{
    /// <summary>
    /// 获取或设置卡片标识。
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    /// 获取或设置卡片标题。
    /// </summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>
    /// 获取或设置一句话说明。
    /// </summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// 获取或设置目标路由（站内相对地址，以 / 开头）。
    /// </summary>
    public string Route { get; set; } = string.Empty;

    /// <summary>
    /// 获取或设置图标键（白名单见 ScreenHubCatalog.IconKeys）。
    /// </summary>
    public string IconKey { get; set; } = string.Empty;

    /// <summary>
    /// 获取或设置卡片主色键（白名单见 ScreenHubCatalog.Accents）。
    /// </summary>
    public string Accent { get; set; } = string.Empty;

    /// <summary>
    /// 获取或设置显示顺序，小的在前。
    /// </summary>
    public int SortOrder { get; set; }

    /// <summary>
    /// 获取或设置是否启用。停用后卡片不出现在根路由枢纽页。
    /// </summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>
    /// 获取或设置创建时间。
    /// </summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>
    /// 获取或设置最后更新时间。
    /// </summary>
    public DateTimeOffset UpdatedAt { get; set; }
}
