using System.Globalization;
using DAP.Core.Shared.Contracts;

namespace DAP.Core.Shared.Catalog;

/// <summary>
/// 定义平台支持的采集服务器类型目录。
/// 服务器级字段在此集中登记，节点只需补齐该类型的必要采集信息。
/// </summary>
public static class AcquisitionServerCatalog
{
    /// <summary>GE Historian 数据库。</summary>
    public const string Historian = "Historian API";

    /// <summary>InfluxDB 时序数据库。</summary>
    public const string InfluxDb = "InfluxDB";

    /// <summary>Modbus 工业协议。</summary>
    public const string Modbus = "Modbus";

    /// <summary>MQTT 消息总线。</summary>
    public const string Mqtt = "MQTT";

    /// <summary>OPC DA 经典接口。</summary>
    public const string OpcDa = "OPC DA";

    /// <summary>通用 HTTP 接口。</summary>
    public const string HttpApi = "HTTP API";

    /// <summary>GE Historian 本地部署的默认 UAA Client，用于换取令牌的 Basic 头。</summary>
    public const string HistorianDefaultClientId = "historian_public_rest_api";

    /// <summary>GE Historian 本地部署的默认 UAA Client 密钥。</summary>
    public const string HistorianDefaultClientSecret = "publicapisecret";

    // 以下三个接口路径已从采集服务器表单移除（GE 各环境一致），仅供运行时兜底与测试页预览；
    // 历史记录中存过自定义路径时仍按存储值优先。
    /// <summary>Historian 换取令牌的内置默认路径。</summary>
    public const string HistorianDefaultOAuthTokenPath = "/uaa/oauth/token";

    /// <summary>Historian 读取最新值的内置默认路径。</summary>
    public const string HistorianDefaultValuePath = "/historian-rest-api/v1/datapoints/currentvalue";

    /// <summary>Historian 读取时间段原始数据的内置默认路径前缀。</summary>
    public const string HistorianDefaultRawDataPathPrefix = "/historian-rest-api/v1/datapoints/raw";

    /// <summary>
    /// 解析 Historian 换取令牌使用的 Client 凭据。
    ///
    /// Client 对由现场 UAA 决定（GE 默认 <see cref="HistorianDefaultClientId"/> /
    /// <see cref="HistorianDefaultClientSecret"/>，现场也可能使用管理员自建的 Client），
    /// 表单中两个输入框均可留空：未配置时回落 GE 默认对，配置了则按存储值使用。
    /// 授权模式由运行时自适应协商（先 password、被拒后回落 client_credentials），
    /// 不再暴露授权模式下拉。
    /// </summary>
    /// <param name="clientId">数据库中存储的 ClientId，可为空。</param>
    /// <param name="clientSecret">数据库中存储的 ClientSecret，可为空。</param>
    /// <returns>实际用于 Basic 认证头的 ClientId 与 ClientSecret。</returns>
    public static (string ClientId, string ClientSecret) ResolveHistorianClientCredentials(
        string? clientId,
        string? clientSecret)
    {
        string trimmedId = clientId?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(trimmedId))
        {
            return (HistorianDefaultClientId, HistorianDefaultClientSecret);
        }

        return (trimmedId,
            string.IsNullOrWhiteSpace(clientSecret) ? HistorianDefaultClientSecret : clientSecret.Trim());
    }

    private static readonly HashSet<string> SupportedAddressSchemes =
        new(StringComparer.OrdinalIgnoreCase) { "http", "https", "tcp", "mqtt", "mqtts" };

    private static readonly IReadOnlyList<AcquisitionServerTypeDescriptor> AllDescriptors =
    [
        new(
            Historian,
            "GE Historian",
            "GE Proficy Historian 时序数据库，通过 REST API 按 Tag 读取最新值或时间段原始数据。",
            "服务器基础地址",
            "例如 http://10.9.3.54:8080（只填到端口，不要带 /historian-rest-api 之类的接口路径）",
            "http://10.9.3.54:8080",
            "Tag 名称",
            "例如 P1P2DCS-MS-/ASSETS/BROKE/LIS4108.MES",
            "Historian 中唯一的点位标识，大小写与连字符需与服务器一致。",
            true,
            "最新值接口路径",
            "例如 /historian-rest-api/v1/datapoints/currentvalue",
            "/historian-rest-api/v1/datapoints/currentvalue",
            [
                new AcquisitionServerFieldDescriptor("clientId", "ClientId", AcquisitionServerFieldTypes.Text,
                    false,
                    HelperText: "现场 UAA 的 Client 标识；留空使用 GE 默认 historian_public_rest_api。",
                    DefaultValue: "historian_public_rest_api", Group: "认证"),
                new AcquisitionServerFieldDescriptor("clientSecret", "ClientSecret",
                    AcquisitionServerFieldTypes.Password,
                    false,
                    HelperText: "Client 密钥；留空使用 GE 默认 publicapisecret，保存后仅掩码回显。",
                    Group: "认证"),
                new AcquisitionServerFieldDescriptor("oauthUsername", "OAuth 用户名", AcquisitionServerFieldTypes.Text,
                    false,
                    HelperText:
                    "password 授权的用户名（Proficy Authentication 用户，GE 默认格式 <主机名>.admin）。填 client_credentials 场景可留空。",
                    Group: "认证"),
                new AcquisitionServerFieldDescriptor("oauthPassword", "OAuth 密码", AcquisitionServerFieldTypes.Password,
                    false,
                    HelperText: "password 授权的密码；保存后仅掩码回显。client_credentials 场景可留空。",
                    Group: "认证"),
                new AcquisitionServerFieldDescriptor("timeoutSeconds", "超时秒数", AcquisitionServerFieldTypes.Number,
                    false,
                    "30",
                    "单次接口调用超时时间。",
                    "30", Group: "请求"),
                new AcquisitionServerFieldDescriptor("ignoreCertificateErrors", "忽略证书错误",
                    AcquisitionServerFieldTypes.Boolean, false,
                    HelperText: "Historian 使用自签名证书时开启。",
                    DefaultValue: "true", Group: "请求")
            ],
            [
                new AcquisitionServerFieldDescriptor("queryMode", "查询模式", AcquisitionServerFieldTypes.Select, false,
                    HelperText: "CurrentValue 为快照；Raw 分页同步原始数据并在中断后续采；CurrentValueAndRaw 仅在快照失败时回退。",
                    DefaultValue: "CurrentValue",
                    Options: ["CurrentValue", "Raw", "CurrentValueAndRaw"])
            ]),
        new(
            InfluxDb,
            "InfluxDB",
            "InfluxDB 时序数据库，按 Bucket 与 Measurement 组织点位，支持 Token 或用户名密码鉴权。",
            "服务器基础地址",
            "例如 http://10.9.3.60:8086（只填到端口）",
            "http://10.9.3.60:8086",
            "Measurement",
            "例如 steam_flow",
            "InfluxDB 中的 measurement 名称。",
            true,
            "健康检查路径",
            "例如 /health",
            "/health",
            [
                new AcquisitionServerFieldDescriptor("organization", "Organization", AcquisitionServerFieldTypes.Text,
                    true,
                    HelperText: "InfluxDB 组织名，写入和查询都需要。", Group: "基础"),
                new AcquisitionServerFieldDescriptor("token", "Token", AcquisitionServerFieldTypes.Password, false,
                    HelperText: "API Token，与用户名密码二选一。", Group: "认证"),
                new AcquisitionServerFieldDescriptor("username", "用户名", AcquisitionServerFieldTypes.Text, false,
                    HelperText: "基础认证用户名。", Group: "认证"),
                new AcquisitionServerFieldDescriptor("password", "密码", AcquisitionServerFieldTypes.Password, false,
                    HelperText: "基础认证密码。", Group: "认证"),
                new AcquisitionServerFieldDescriptor("healthPath", "健康检查路径", AcquisitionServerFieldTypes.Text, false,
                    "/health",
                    "用于连通性测试的相对路径。",
                    "/health", Group: "接口"),
                new AcquisitionServerFieldDescriptor("queryPath", "查询路径前缀", AcquisitionServerFieldTypes.Text, false,
                    "/api/v2/query",
                    "Flux 查询接口路径。",
                    "/api/v2/query", Group: "接口"),
                new AcquisitionServerFieldDescriptor("useMockResponses", "使用 Mock 响应",
                    AcquisitionServerFieldTypes.Boolean, false,
                    HelperText: "开启后不访问真实 InfluxDB，仅用于前端联调。",
                    DefaultValue: "false", Group: "调试"),
                new AcquisitionServerFieldDescriptor("timeoutSeconds", "超时秒数", AcquisitionServerFieldTypes.Number,
                    false,
                    "15",
                    "单次请求超时时间。",
                    "15", Group: "请求"),
                new AcquisitionServerFieldDescriptor("ignoreCertificateErrors", "忽略证书错误",
                    AcquisitionServerFieldTypes.Boolean, false,
                    HelperText: "自签名证书场景下开启。",
                    DefaultValue: "false", Group: "请求")
            ],
            [
                new AcquisitionServerFieldDescriptor("bucket", "Bucket", AcquisitionServerFieldTypes.Text, true,
                    HelperText: "数据所在的 bucket 名称。"),
                new AcquisitionServerFieldDescriptor("field", "Field", AcquisitionServerFieldTypes.Text, false,
                    "value",
                    "measurement 下的字段键。",
                    "value")
            ]),
        new(
            Modbus,
            "Modbus",
            "Modbus TCP 工业协议，按寄存器地址读取数值。",
            "连接地址",
            "例如 tcp://192.168.1.10:502",
            "tcp://192.168.1.10:502",
            "寄存器地址",
            "例如 0 或 40001",
            "填写零起始地址，或保持寄存器 40001 至 49999。采样时间为平台读取时间。",
            false,
            null,
            null,
            null,
            [
                new AcquisitionServerFieldDescriptor("protocolVariant", "协议变体", AcquisitionServerFieldTypes.Select,
                    false, HelperText: "目前仅实现 TCP；RTU 配置可保留，但不支持采集。",
                    DefaultValue: "TCP", Options: ["TCP", "RTU"], Group: "基础"),
                new AcquisitionServerFieldDescriptor("baudRate", "波特率", AcquisitionServerFieldTypes.Number, false,
                    "9600", "RTU 参数，仅保留已有配置。", "9600", Group: "基础"),
                new AcquisitionServerFieldDescriptor("unitId", "默认从站地址", AcquisitionServerFieldTypes.Number, false,
                    "1",
                    "节点未单独指定时使用的从站地址。",
                    "1", Group: "基础")
            ],
            [
                new AcquisitionServerFieldDescriptor("slaveId", "从站地址", AcquisitionServerFieldTypes.Number, false,
                    "1",
                    "留空时使用服务器上的默认从站地址。"),
                new AcquisitionServerFieldDescriptor("registerDataType", "寄存器数据类型", AcquisitionServerFieldTypes.Select,
                    false,
                    HelperText: "按设备手册选择；默认 UInt16。",
                    DefaultValue: "UInt16",
                    Options: ["Int16", "UInt16", "Int32", "UInt32", "Float32", "Float64"]),
                new AcquisitionServerFieldDescriptor("functionCode", "寄存器类型", AcquisitionServerFieldTypes.Select,
                    false, HelperText: "默认读取保持寄存器（功能码 03）。",
                    DefaultValue: "3", Options: ["3", "4"]),
                new AcquisitionServerFieldDescriptor("wordOrder", "字序", AcquisitionServerFieldTypes.Select,
                    false, HelperText: "多寄存器数值按设备手册选择字序；默认高字在前。",
                    DefaultValue: "BigEndian", Options: ["BigEndian", "LittleEndian"]),
                new AcquisitionServerFieldDescriptor("scale", "比例系数", AcquisitionServerFieldTypes.Number, false,
                    "1",
                    "原始值乘以该系数得到工程值。",
                    "1")
            ]),
        new(
            Mqtt,
            "MQTT",
            "MQTT 消息总线，按 Topic 订阅采集点的最新消息。",
            "Broker 地址",
            "例如 mqtt://broker.local:1883",
            "mqtt://broker.local:1883",
            "Topic",
            "例如 factory/steam/flow",
            "订阅该 Topic 即可获得该采集点的最新值。",
            false,
            null,
            null,
            null,
            [
                new AcquisitionServerFieldDescriptor("clientId", "ClientId", AcquisitionServerFieldTypes.Text, false,
                    "dap-collector",
                    "取前 5 位字母或数字作为前缀，系统追加实例标识避免相互踢出。",
                    "dap-collector", Group: "基础"),
                new AcquisitionServerFieldDescriptor("username", "用户名", AcquisitionServerFieldTypes.Text, false,
                    HelperText: "可选。", Group: "认证"),
                new AcquisitionServerFieldDescriptor("password", "密码", AcquisitionServerFieldTypes.Password, false,
                    HelperText: "可选。", Group: "认证"),
                new AcquisitionServerFieldDescriptor("responseValuePath", "JSON 数值路径", AcquisitionServerFieldTypes.Text,
                    false, "value", "点分路径，例如 data.value。", "value", Group: "解析"),
                new AcquisitionServerFieldDescriptor("responseTimestampPath", "JSON 源时间路径", AcquisitionServerFieldTypes.Text,
                    false, "timestamp", "时间必须包含时区，例如 2026-12-22T12:00:00Z。", "timestamp", Group: "解析")
            ],
            [
                new AcquisitionServerFieldDescriptor("qos", "QoS", AcquisitionServerFieldTypes.Select, false,
                    HelperText: "订阅服务质量。",
                    DefaultValue: "0",
                    Options: ["0", "1", "2"]),
                new AcquisitionServerFieldDescriptor("retain", "接受保留消息", AcquisitionServerFieldTypes.Boolean, false,
                    HelperText: "是否接受 Broker 在订阅时发送的保留消息。",
                    DefaultValue: "false")
            ]),
        new(
            OpcDa,
            "OPC DA",
            "OPC DA 经典接口，通过 OPC Server 浏览采集点。",
            "OPC Server 地址",
            "例如 opcda://compressor/station-03",
            "opcda://compressor/station-03",
            "Item ID",
            "例如 Channel1.Device1.Tag001",
            "OPC Server 中可浏览到的 Item 标识。",
            false,
            null,
            null,
            null,
            [
                new AcquisitionServerFieldDescriptor("progId", "ProgID", AcquisitionServerFieldTypes.Text, false,
                    "OPC.Server",
                    "OPC Server 的 ProgID。",
                    "OPC.Server", Group: "基础"),
                new AcquisitionServerFieldDescriptor("clsId", "CLSID", AcquisitionServerFieldTypes.Text, false,
                    HelperText: "OPC Server 的 CLSID。", Group: "基础")
            ],
            [
                new AcquisitionServerFieldDescriptor("groupName", "组名", AcquisitionServerFieldTypes.Text, false,
                    HelperText: "OPC 分组名称，可留空。")
            ]),
        new(
            HttpApi,
            "HTTP API",
            "通用 HTTP 接口，需配置完整请求路径，支持调用测试并读取返回值。",
            "API 基地址",
            "例如 http://api.local:8080（只填到端口，不要带接口路径）",
            "http://api.local:8080",
            "数据标识",
            "例如 steam_flow",
            "返回报文中定位该采集点数值所使用的字段名或 JSON 路径。",
            true,
            "接口请求路径",
            "例如 /api/metrics/current（相对基地址的完整路径）",
            "/",
            [
                new AcquisitionServerFieldDescriptor("httpMethod", "请求方法", AcquisitionServerFieldTypes.Select, false,
                    HelperText: "接口测试使用的 HTTP 方法。",
                    DefaultValue: "GET",
                    Options: ["GET", "POST"], Group: "请求"),
                new AcquisitionServerFieldDescriptor("apiKey", "API Key", AcquisitionServerFieldTypes.Password, false,
                    HelperText: "将以 X-Api-Key 请求头发送。", Group: "认证"),
                new AcquisitionServerFieldDescriptor("authHeaderName", "认证请求头名称", AcquisitionServerFieldTypes.Text,
                    false,
                    "Authorization",
                    "填写完整的请求头名称。",
                    "Authorization", Group: "认证"),
                new AcquisitionServerFieldDescriptor("authToken", "认证令牌", AcquisitionServerFieldTypes.Password, false,
                    HelperText: "将以 Bearer 方式填充到认证请求头。", Group: "认证"),
                new AcquisitionServerFieldDescriptor("requestBody", "请求体模板", AcquisitionServerFieldTypes.Text, false,
                    HelperText: "POST 时的 JSON 请求体，可用 {identifier} 占位。", Group: "请求"),
                new AcquisitionServerFieldDescriptor("responseValuePath", "取值路径", AcquisitionServerFieldTypes.Text,
                    false,
                    "data.value",
                    "从返回报文中取值的 JSON 路径。", Group: "解析"),
                new AcquisitionServerFieldDescriptor("responseTimestampPath", "源时间路径", AcquisitionServerFieldTypes.Text,
                    false,
                    "data.timestamp",
                    "采集入库必须提供含时区的 ISO-8601 源时间；调试读取可留空。", Group: "解析"),
                new AcquisitionServerFieldDescriptor("timeoutSeconds", "超时秒数", AcquisitionServerFieldTypes.Number,
                    false,
                    "15",
                    "单次请求超时时间。",
                    "15", Group: "请求"),
                new AcquisitionServerFieldDescriptor("ignoreCertificateErrors", "忽略证书错误",
                    AcquisitionServerFieldTypes.Boolean, false,
                    HelperText: "自签名证书场景下开启。",
                    DefaultValue: "false", Group: "请求")
            ],
            [
                new AcquisitionServerFieldDescriptor("apiPath", "接口请求路径", AcquisitionServerFieldTypes.Text, true,
                    "/api/metrics/current",
                    "相对服务器基地址的完整路径，接口测试会直接访问该地址。")
            ])
    ];

    /// <summary>
    /// 获取全部采集服务器类型描述。
    /// </summary>
    public static IReadOnlyList<AcquisitionServerTypeDescriptor> Descriptors => AllDescriptors;

    /// <summary>
    /// 按类型键查找服务器类型描述。
    /// </summary>
    /// <param name="serverType">服务器类型键。</param>
    /// <returns>类型描述，未注册时返回 <see langword="null"/>。</returns>
    public static AcquisitionServerTypeDescriptor? Find(string? serverType)
    {
        if (string.IsNullOrWhiteSpace(serverType))
        {
            return null;
        }

        string normalized = serverType.Trim();
        return AllDescriptors.FirstOrDefault(descriptor =>
            string.Equals(descriptor.ServerType, normalized, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 判断服务器类型是否已注册。
    /// </summary>
    /// <param name="serverType">服务器类型键。</param>
    /// <returns>已注册返回 <see langword="true"/>。</returns>
    public static bool IsKnownType(string? serverType)
    {
        return Find(serverType) is not null;
    }

    /// <summary>
    /// 获取指定类型的服务器级配置字段。
    /// </summary>
    /// <param name="serverType">服务器类型键。</param>
    /// <returns>字段描述集合。</returns>
    public static IReadOnlyCollection<AcquisitionServerFieldDescriptor> GetServerFields(string serverType)
    {
        return Find(serverType)?.ServerFields ?? [];
    }

    /// <summary>
    /// 获取指定类型某个服务器级字段的登记默认值。
    /// 采集服务器信息统一保存在数据表中，运行时缺失的字段回落到这里登记的默认值。
    /// </summary>
    /// <param name="serverType">服务器类型键。</param>
    /// <param name="key">字段键。</param>
    /// <returns>默认值，未登记时返回空字符串。</returns>
    public static string GetServerFieldDefault(string serverType, string key)
    {
        return GetServerFields(serverType)
                   .FirstOrDefault(field => string.Equals(field.Key, key, StringComparison.OrdinalIgnoreCase))
                   ?.DefaultValue ??
               string.Empty;
    }

    /// <summary>
    /// 获取指定类型的节点级配置字段。
    /// </summary>
    /// <param name="serverType">服务器类型键。</param>
    /// <returns>字段描述集合。</returns>
    public static IReadOnlyCollection<AcquisitionServerFieldDescriptor> GetNodeFields(string serverType)
    {
        return Find(serverType)?.NodeFields ?? [];
    }

    /// <summary>
    /// 判断配置键是否属于该类型的服务器级密钥字段。
    /// </summary>
    /// <param name="serverType">服务器类型键。</param>
    /// <param name="key">配置键。</param>
    /// <returns>是密钥字段返回 <see langword="true"/>。</returns>
    public static bool IsServerSecret(string serverType, string key)
    {
        return GetServerFields(serverType).Any(field =>
            field.FieldType == AcquisitionServerFieldTypes.Password &&
            string.Equals(field.Key, key, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 校验服务器配置，返回全部错误说明。
    /// </summary>
    /// <param name="serverType">服务器类型键。</param>
    /// <param name="address">服务器基础地址。</param>
    /// <param name="configuration">配置项。</param>
    /// <returns>错误说明集合，通过时为空集合。</returns>
    public static IReadOnlyCollection<string> ValidateServer(
        string serverType,
        string? address,
        IReadOnlyDictionary<string, string> configuration)
    {
        AcquisitionServerTypeDescriptor? descriptor = Find(serverType);
        if (descriptor is null)
        {
            return [$"不支持的采集服务器类型：{serverType}。"];
        }

        List<string> errors = [];
        if (string.IsNullOrWhiteSpace(address))
        {
            errors.Add($"{descriptor.AddressLabel}不能为空。");
        }
        else
        {
            errors.AddRange(ValidateAddress(address, descriptor));
        }

        foreach (AcquisitionServerFieldDescriptor field in descriptor.ServerFields.Where(field => field.IsRequired))
        {
            if (!configuration.TryGetValue(field.Key, out string? value) || string.IsNullOrWhiteSpace(value))
            {
                errors.Add($"{field.Label}不能为空。");
            }
        }

        if (Uri.TryCreate(address, UriKind.Absolute, out Uri? endpoint))
        {
            if (descriptor.ServerType == Modbus && endpoint.Scheme != "tcp")
            {
                errors.Add("Modbus TCP 地址必须使用 tcp:// 并包含端口。");
            }

            if (descriptor.ServerType == Modbus && endpoint.Port <= 0)
            {
                errors.Add("Modbus TCP 地址必须包含有效端口。");
            }

            if (descriptor.ServerType == Mqtt && endpoint.Scheme is not ("mqtt" or "mqtts"))
            {
                errors.Add("MQTT 地址必须使用 mqtt:// 或 mqtts://。");
            }

            if (descriptor.ServerType is Modbus or Mqtt &&
                (endpoint.UserInfo.Length > 0 || endpoint.AbsolutePath != "/" ||
                 endpoint.Query.Length > 0 || endpoint.Fragment.Length > 0))
            {
                errors.Add("地址只能包含协议、主机与端口，凭据请填写在认证配置中。");
            }
        }

        if (descriptor.ServerType == Modbus && configuration.TryGetValue("unitId", out string? unitId) &&
            !string.IsNullOrWhiteSpace(unitId) &&
            (!byte.TryParse(unitId, out byte parsedUnit) || parsedUnit is < 1 or > 247))
        {
            errors.Add("Modbus 默认从站地址必须为 1 至 247。");
        }

        return errors;
    }

    /// <summary>
    /// 校验节点采集信息，返回全部错误说明。
    /// </summary>
    /// <param name="serverType">服务器类型键。</param>
    /// <param name="identifier">节点数据标识。</param>
    /// <param name="nodeConfiguration">节点级配置。</param>
    /// <returns>错误说明集合，通过时为空集合。</returns>
    public static IReadOnlyCollection<string> ValidateNode(
        string serverType,
        string? identifier,
        IReadOnlyDictionary<string, string> nodeConfiguration)
    {
        AcquisitionServerTypeDescriptor? descriptor = Find(serverType);
        if (descriptor is null)
        {
            return [$"不支持的采集服务器类型：{serverType}。"];
        }

        List<string> errors = [];
        if (string.IsNullOrWhiteSpace(identifier))
        {
            errors.Add($"{descriptor.IdentifierLabel}不能为空。");
        }

        foreach (AcquisitionServerFieldDescriptor field in descriptor.NodeFields.Where(field => field.IsRequired))
        {
            if (!nodeConfiguration.TryGetValue(field.Key, out string? value) || string.IsNullOrWhiteSpace(value))
            {
                errors.Add($"{field.Label}不能为空。");
            }
        }

        if (descriptor.ServerType == Mqtt && !string.IsNullOrWhiteSpace(identifier) &&
            (identifier.Contains('+') || identifier.Contains('#') || identifier.Contains('\0')))
        {
            errors.Add("MQTT Topic 必须是具体主题，不能包含通配符。");
        }

        if (descriptor.ServerType == Mqtt && nodeConfiguration.TryGetValue("qos", out string? qos) &&
            !string.IsNullOrWhiteSpace(qos) && qos is not ("0" or "1" or "2"))
        {
            errors.Add("MQTT QoS 必须为 0、1 或 2。");
        }

        if (descriptor.ServerType == Mqtt && nodeConfiguration.TryGetValue("retain", out string? retain) &&
            !string.IsNullOrWhiteSpace(retain) && !bool.TryParse(retain, out _))
        {
            errors.Add("MQTT 保留消息选项必须为 true 或 false。");
        }

        if (descriptor.ServerType == Modbus)
        {
            if (!int.TryParse(identifier, NumberStyles.None, CultureInfo.InvariantCulture, out int register) ||
                register is < 0 or > 65535)
            {
                errors.Add("Modbus 寄存器地址必须为 0 至 65535 的整数。");
            }

            if (nodeConfiguration.TryGetValue("slaveId", out string? slave) && !string.IsNullOrWhiteSpace(slave) &&
                (!byte.TryParse(slave, out byte id) || id is < 1 or > 247))
            {
                errors.Add("Modbus 从站地址必须为 1 至 247。");
            }

            if (nodeConfiguration.TryGetValue("scale", out string? scale) && !string.IsNullOrWhiteSpace(scale) &&
                !decimal.TryParse(scale, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            {
                errors.Add("Modbus 比例系数必须为有效数字。");
            }

            if (nodeConfiguration.TryGetValue("registerDataType", out string? type) &&
                !string.IsNullOrWhiteSpace(type) &&
                type is not ("Int16" or "UInt16" or "Int32" or "UInt32" or "Float32" or "Float64"))
            {
                errors.Add("Modbus 寄存器数据类型不受支持。");
            }

            int registerCount = type switch
            {
                "Int32" or "UInt32" or "Float32" => 2,
                "Float64" => 4,
                _ => 1
            };
            if (register is >= 0 and <= 65535 && register is not (>= 40001 and <= 49999) &&
                register + registerCount > 65536)
            {
                errors.Add("Modbus 寄存器地址和数据类型超出可读取范围。");
            }

            if (nodeConfiguration.TryGetValue("functionCode", out string? function) &&
                !string.IsNullOrWhiteSpace(function) && function is not ("3" or "4"))
            {
                errors.Add("Modbus 寄存器类型必须为功能码 3 或 4。");
            }

            if (register is >= 40001 and <= 49999 && function == "4")
            {
                errors.Add("40001 格式仅适用于保持寄存器；输入寄存器请使用零起始地址。");
            }

            if (nodeConfiguration.TryGetValue("wordOrder", out string? order) &&
                !string.IsNullOrWhiteSpace(order) && order is not ("BigEndian" or "LittleEndian"))
            {
                errors.Add("Modbus 字序不受支持。");
            }
        }

        return errors;
    }

    /// <summary>
    /// 规范化服务器基础地址，去除末尾斜杠。
    /// </summary>
    /// <param name="address">原始地址。</param>
    /// <returns>规范化后的地址。</returns>
    public static string NormalizeAddress(string? address)
    {
        return string.IsNullOrWhiteSpace(address) ? string.Empty : address.Trim().TrimEnd('/');
    }

    /// <summary>
    /// 合并请求配置与默认值，忽略空值键。
    /// </summary>
    /// <param name="serverType">服务器类型键。</param>
    /// <param name="configuration">请求配置。</param>
    /// <returns>合并后的配置。</returns>
    public static Dictionary<string, string> MergeWithDefaults(
        string serverType,
        IReadOnlyDictionary<string, string>? configuration)
    {
        Dictionary<string, string> merged = new(StringComparer.OrdinalIgnoreCase);

        foreach (AcquisitionServerFieldDescriptor field in GetServerFields(serverType))
        {
            if (!string.IsNullOrWhiteSpace(field.DefaultValue))
            {
                merged[field.Key] = field.DefaultValue;
            }
        }

        if (configuration is not null)
        {
            foreach (KeyValuePair<string, string> item in configuration)
            {
                if (!string.IsNullOrWhiteSpace(item.Key))
                {
                    merged[item.Key.Trim()] = item.Value ?? string.Empty;
                }
            }
        }

        return merged;
    }

    private static IEnumerable<string> ValidateAddress(string address, AcquisitionServerTypeDescriptor descriptor)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? uri))
        {
            yield return $"{descriptor.AddressLabel}不是合法的绝对地址。";
            yield break;
        }

        if (!SupportedAddressSchemes.Contains(uri.Scheme))
        {
            yield return $"{descriptor.AddressLabel}仅支持 http、https、tcp、mqtt 或 mqtts 协议，当前为 {uri.Scheme}。";
        }

        // 地址只应到主机、端口与上下文路径；填入接口路径会在运行时与接口路径重复拼接。
        // 若地址尾部与该类型登记的接口路径前缀重复，直接拦截以避免 404。
        string path = uri.AbsolutePath.Trim('/');
        if (path.Length > 0 && LooksLikeInterfacePath(path))
        {
            yield return
                $"{descriptor.AddressLabel}只填到主机和端口，不要包含接口路径；接口路径请在下方接口配置中单独填写。";
        }
    }

    private static bool LooksLikeInterfacePath(string path)
    {
        // 多段路径一定是误填；单段路径中包含 api、rest、v1 等接口特征时同样视为误填。
        if (path.Contains('/'))
        {
            return true;
        }

        string[] apiPrefixHints = ["api", "rest", "service", "endpoint", "query"];
        return apiPrefixHints.Any(hint =>
                   path.Contains(hint, StringComparison.OrdinalIgnoreCase)) ||
               (path.StartsWith("v", StringComparison.OrdinalIgnoreCase) &&
                path.Length > 1 &&
                path.Skip(1).All(char.IsDigit));
    }
}
