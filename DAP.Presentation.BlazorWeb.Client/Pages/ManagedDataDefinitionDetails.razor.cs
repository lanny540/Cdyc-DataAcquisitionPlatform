using System.Text.Json;
using DAP.Core.Shared.Catalog;
using DAP.Core.Shared.Contracts;
using DAP.Presentation.BlazorWeb.Client.Services;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace DAP.Presentation.BlazorWeb.Client.Pages;

/// <summary>
/// 表示后台数据节点详情页的交互逻辑。
/// </summary>
public partial class ManagedDataDefinitionDetails : IAsyncDisposable
{
    /// <summary>
    /// 折线图统一呈现配置：数据点标记、加粗线条、坐标轴线与悬停提示。
    /// 纵轴标题取最近一条记录的单位，让量纲在图上一目了然。
    /// 无记录时不设标题（该属性仅在图表分支被求值，此处防御式判空避免越界）。
    /// </summary>
    private LineChartOptions ChartOptions =>
        PlatformChartDefaults.CreateLineOptions(
            _historyTrendRecords.Length > 0 ? ResolveUnit(_historyTrendRecords[^1].Unit) : null,
            "采集时间");

    private static readonly JsonSerializerOptions JsonSerializerOptions = new() { WriteIndented = true };

    [Inject] private IPlatformApiClient PlatformApiClient { get; set; } = null!;
    [Inject] private NavigationManager NavigationManager { get; set; } = null!;
    [Inject] private ISnackbar Snackbar { get; set; } = null!;

    [Parameter] public Guid Id { get; set; }
    [SupplyParameterFromQuery(Name = "from")] public string? From { get; set; }

    private ManagedDataDefinitionDetailsDto? _details;
    private ManagedDataExecutionResultDto? _lastExecutionResult;
    private ManagedDataExecutionResultDto? _liveCurrentSnapshot;
    private CancellationTokenSource? _autoRefreshCts;
    private Task? _autoRefreshTask;
    private bool _isLoading = true;
    private bool _isExecuting;
    private bool _isAutoRefreshing;
    private bool _isInfoDrawerOpen;
    private bool _isEditorOpen;
    private int _historyLimit = 50;
    private int _historyRowsPerPage = 10;
    private int _secondsUntilNextRefresh;
    private string? _message;
    private string? _autoRefreshError;
    private Severity _messageSeverity = Severity.Info;
    private static readonly int[] HistoryPageSizeOptions = [10, 20, 50];

    // —— 派生数据缓存：自动刷新循环每秒渲染一次，而这些派生值只在 _details 变化时才会变。
    // 若作为计算属性按需求值，每秒要做 5 次 JSON 解析与十余次排序分配；改为加载时算一次。
    private CollectionDataRecordDto[] _historyTrendRecords = [];
    private Dictionary<string, string> _configurationItems = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _businessTagItems = new(StringComparer.OrdinalIgnoreCase);
    private List<ChartSeries<double>> _historyChartSeries = [];
    private string[] _historyChartLabels = [];
    private string _latestTrendDeltaText = "历史点位不足，暂无法计算波动趋势。";
    private string _historyRangeText = "--";
    private string _formattedConfigurationJson = "{}";

    /// <summary>
    /// 计算派生数据缓存。必须在 <see cref="_details"/> 赋值后调用，
    /// 保证属性读取方拿到的都是与当前详情一致的快照。
    /// </summary>
    private void BuildDisplayCaches()
    {
        if (_details is null)
        {
            _historyTrendRecords = [];
            _configurationItems = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            _businessTagItems = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            _historyChartSeries = [];
            _historyChartLabels = [];
            _latestTrendDeltaText = "历史点位不足，暂无法计算波动趋势。";
            _historyRangeText = "--";
            _formattedConfigurationJson = "{}";
            return;
        }

        ManagedDataDefinitionDto definition = _details.Definition;
        _historyTrendRecords = _details.RecentRecords.OrderBy(item => item.CollectedAt).ToArray();
        _configurationItems = ParseJsonDictionary(definition.ConfigurationJson);
        _businessTagItems = ParseJsonDictionary(definition.BusinessTagsJson);
        _formattedConfigurationJson = FormatJson(definition.ConfigurationJson);

        _historyChartSeries = _historyTrendRecords.Length == 0
            ? []
            :
            [
                new ChartSeries<double>
                {
                    Name = definition.Name,
                    Data = _historyTrendRecords.Select(item => decimal.ToDouble(item.Value)).ToArray()
                }
            ];
        _historyChartLabels = BuildHistoryChartLabels();
        _latestTrendDeltaText = BuildLatestTrendDeltaText();
        _historyRangeText = BuildHistoryRangeText();
    }

    private IReadOnlyDictionary<string, string> ConfigurationItems => _configurationItems;

    private IReadOnlyDictionary<string, string> BusinessTagItems => _businessTagItems;

    /// <summary>代码面板展示的美化配置 JSON（随详情加载缓存，不再每秒重排）。</summary>
    private string FormattedConfigurationJson => _formattedConfigurationJson;

    private CollectionDataRecordDto[] HistoryTrendRecords => _historyTrendRecords;

    private List<ChartSeries<double>> HistoryChartSeries => _historyChartSeries;

    private string[] HistoryChartLabels => _historyChartLabels;

    private bool HasLiveCurrentSnapshot =>
        _liveCurrentSnapshot is { Success: true, ParsedValue: not null };

    private string CurrentValueText =>
        HasLiveCurrentSnapshot
            ? $"{_liveCurrentSnapshot!.ParsedValue!.Value:0.###} {ResolveUnit(_liveCurrentSnapshot.Unit)}".Trim()
            : FormatRecordValue(_details?.CurrentRecord);

    private string CurrentValueSourceText => HasLiveCurrentSnapshot ? "实时读取快照" : "数据库最近一次入库值";

    private string CurrentValueTimestampText =>
        HasLiveCurrentSnapshot
            ? FormatDateTime(_liveCurrentSnapshot!.SampledAt ?? _liveCurrentSnapshot.ExecutedAt)
            : FormatDateTime(_details?.CurrentRecord?.CollectedAt);

    private string CurrentValueFootnote =>
        HasLiveCurrentSnapshot
            ? $"自动刷新于 {FormatDateTime(_liveCurrentSnapshot!.ExecutedAt)}"
            : "当前还没有实时读取结果，展示的是已入库历史数据。";

    private string LatestTrendDeltaText => _latestTrendDeltaText;

    private string BuildLatestTrendDeltaText()
    {
        if (_historyTrendRecords.Length < 2)
        {
            return "历史点位不足，暂无法计算波动趋势。";
        }

        CollectionDataRecordDto latest = _historyTrendRecords[^1];
        CollectionDataRecordDto previous = _historyTrendRecords[^2];
        decimal delta = latest.Value - previous.Value;
        string unit = ResolveUnit(latest.Unit);

        return delta switch
        {
            > 0 => $"较上一点上升 +{delta:0.###} {unit}".Trim(),
            < 0 => $"较上一点下降 {delta:0.###} {unit}".Trim(),
            _ => "较上一点无变化"
        };
    }

    private string HistoryRangeText => _historyRangeText;

    private string BuildHistoryRangeText()
    {
        if (_historyTrendRecords.Length == 0)
        {
            return "--";
        }

        decimal min = _historyTrendRecords.Min(item => item.Value);
        decimal max = _historyTrendRecords.Max(item => item.Value);
        string unit = ResolveUnit(_historyTrendRecords[^1].Unit);
        return $"{min:0.###} - {max:0.###} {unit}".Trim();
    }

    private bool IsMqttNode => _details?.Definition.AcquisitionType == AcquisitionServerCatalog.Mqtt;

    private string AutoRefreshSummary =>
        _details is null
            ? "--"
            : _details.Definition.IsEnabled
                ? IsMqttNode
                    ? "MQTT 消息到达时自动入库，页面定期刷新已入库数据。"
                    : $"当前节点已开启自动轮询，系统会每 {FormatInterval(_details.Definition.CollectionIntervalSeconds)} 执行一次实时读取。"
                : "当前节点已停用，自动刷新已暂停。";

    private string NextRefreshDisplay =>
        _details is null || !_details.Definition.IsEnabled
            ? "已暂停"
            : _isAutoRefreshing
                ? "刷新中..."
                : _secondsUntilNextRefresh <= 0
                    ? "即将刷新"
                    : $"{_secondsUntilNextRefresh} 秒后";

    private double AutoRefreshProgress
    {
        get
        {
            if (_details is null || !_details.Definition.IsEnabled)
            {
                return 0;
            }

            int interval = GetRefreshIntervalSeconds();
            if (_isAutoRefreshing)
            {
                return 100;
            }

            return Math.Clamp((interval - _secondsUntilNextRefresh) * 100d / interval, 0, 100);
        }
    }

    protected override async Task OnParametersSetAsync()
    {
        _liveCurrentSnapshot = null;
        _lastExecutionResult = null;
        _autoRefreshError = null;
        await LoadAsync();
    }

    /// <summary>
    /// 载入节点详情。实时读取属于「锦上添花」的补充数据，且采集服务器不可达时会等到超时，
    /// 因此先渲染详情再在后台刷新当前值，避免首屏被上游超时阻塞。
    /// </summary>
    private async Task LoadAsync(bool skipLiveRefresh = false)
    {
        _isLoading = true;
        _message = null;

        try
        {
            _details = await PlatformApiClient.GetManagedDataDefinitionDetailsAsync(Id, _historyLimit);
            BuildDisplayCaches();
            RestartAutoRefreshLoop();

            if (!skipLiveRefresh && _details.Definition.IsEnabled && !HasLiveCurrentSnapshot)
            {
                _ = RefreshCurrentValueInBackgroundAsync();
            }
        }
        catch (Exception ex)
        {
            _details = null;
            BuildDisplayCaches();
            StopAutoRefreshLoop();
            _message = $"节点详情加载失败：{UserFacingErrors.Describe(ex)}";
            _messageSeverity = Severity.Error;
        }
        finally
        {
            _isLoading = false;
        }
    }

    /// <summary>
    /// 执行调试读取或立即采集。结果用浮动 toast 即时反馈（原来写入顶部提示条后会被
    /// 随后的 LoadAsync 清空，用户几乎看不到；toast 不受页面刷新影响）。
    /// 详细结果保留在页面底部「最近一次读取结果」摘要卡中。
    /// </summary>
    private async Task ExecuteAsync(bool isCollect)
    {
        if (_details is null)
        {
            return;
        }

        _isExecuting = true;

        try
        {
            _lastExecutionResult = isCollect
                ? await PlatformApiClient.CollectManagedDataDefinitionAsync(_details.Definition.Id)
                : await PlatformApiClient.DebugReadManagedDataDefinitionAsync(_details.Definition.Id);

            if (_lastExecutionResult.Success && _lastExecutionResult.ParsedValue.HasValue)
            {
                _liveCurrentSnapshot = _lastExecutionResult;
                _autoRefreshError = null;
                ResetCountdown();
            }

            (string message, Severity severity) =
                PlatformExecutionToasts.ForManagedDataExecution(_lastExecutionResult, isCollect);
            PlatformExecutionToasts.Publish(Snackbar, message, severity);

            await LoadAsync();
        }
        catch (Exception ex)
        {
            PlatformExecutionToasts.Publish(
                Snackbar, $"节点执行失败：{UserFacingErrors.Describe(ex)}", Severity.Error);
        }
        finally
        {
            _isExecuting = false;
        }
    }

    private void GoBack()
    {
        NavigationManager.NavigateTo(From == "collection-points" ? "/collection-points" : "/managed-data-definitions");
    }

    private void OpenInfoDrawer()
    {
        _isInfoDrawerOpen = true;
    }

    private void CloseInfoDrawer()
    {
        _isInfoDrawerOpen = false;
    }

    /// <summary>进入整页编辑视图（与采集服务器页一致），节点标识由路由参数 Id 提供。</summary>
    private void OpenEditor()
    {
        _isEditorOpen = true;
    }

    /// <summary>取消编辑，关闭整页编辑视图回到详情。</summary>
    private void CloseEditor()
    {
        _isEditorOpen = false;
    }

    /// <summary>编辑保存成功后关闭编辑视图并刷新详情，让当前值、历史趋势与配置摘要立即反映最新配置。</summary>
    private async Task OnEditorSaved(ManagedDataDefinitionDto saved)
    {
        _isEditorOpen = false;
        _message = $"采集节点 {saved.Code} 已保存。";
        _messageSeverity = Severity.Success;
        await LoadAsync(true);
    }

    private async Task OnHistoryLimitChanged(int value)
    {
        _historyLimit = value;
        await LoadAsync();
    }

    /// <summary>
    /// 在后台补一次实时读取。失败只记录到自动刷新提示，不影响详情主体渲染。
    /// </summary>
    private async Task RefreshCurrentValueInBackgroundAsync()
    {
        try
        {
            await RefreshCurrentValueAsync(false, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _autoRefreshError = $"实时读取失败：{UserFacingErrors.Describe(ex)}";
        }

        await InvokeAsync(StateHasChanged);
    }

    private async Task RefreshCurrentValueAsync(bool setStatusMessage, CancellationToken cancellationToken)
    {
        if (_details is null || !_details.Definition.IsEnabled)
        {
            return;
        }

        _isAutoRefreshing = true;

        try
        {
            if (IsMqttNode)
            {
                _details = await PlatformApiClient.GetManagedDataDefinitionDetailsAsync(Id, _historyLimit,
                    cancellationToken);
                _liveCurrentSnapshot = null;
                BuildDisplayCaches();
                _autoRefreshError = null;
                return;
            }

            ManagedDataExecutionResultDto result =
                await PlatformApiClient.DebugReadManagedDataDefinitionAsync(_details.Definition.Id, cancellationToken);

            if (result is { Success: true, ParsedValue: not null })
            {
                _liveCurrentSnapshot = result;
                _lastExecutionResult = result;
                _autoRefreshError = null;
            }
            else
            {
                _autoRefreshError = result.ErrorMessage ?? result.StatusMessage;
            }

            if (setStatusMessage)
            {
                _message = result.Success
                    ? result.StatusMessage
                    : $"实时刷新失败：{result.ErrorMessage ?? result.StatusMessage}";
                _messageSeverity = result.Success ? Severity.Success : Severity.Warning;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 页面离开或节点被停用时的正常取消，不作为错误提示。
        }
        catch (OperationCanceledException)
        {
            // 上游 HTTP 超时会以 TaskCanceledException 抛出，转成可读的连接提示。
            _autoRefreshError = "实时读取超时，请检查采集服务器是否可达。";
        }
        catch (Exception ex)
        {
            _autoRefreshError = $"实时读取失败：{UserFacingErrors.Describe(ex)}";

            if (setStatusMessage)
            {
                _message = _autoRefreshError;
                _messageSeverity = Severity.Warning;
            }
        }
        finally
        {
            _isAutoRefreshing = false;
            await InvokeAsync(StateHasChanged);
        }
    }

    private void RestartAutoRefreshLoop()
    {
        StopAutoRefreshLoop();

        if (_details is null || !_details.Definition.IsEnabled)
        {
            _secondsUntilNextRefresh = 0;
            return;
        }

        ResetCountdown();
        _autoRefreshCts = new CancellationTokenSource();
        _autoRefreshTask = RunAutoRefreshLoopAsync(_autoRefreshCts.Token);
    }

    private async Task RunAutoRefreshLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
                await ProcessAutoRefreshTickAsync(cancellationToken);
                await InvokeAsync(StateHasChanged);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task ProcessAutoRefreshTickAsync(CancellationToken cancellationToken)
    {
        if (!CanAutoRefresh())
        {
            _secondsUntilNextRefresh = 0;
            return;
        }

        DecrementRefreshCountdown();

        if (!ShouldRefreshCurrentValue())
        {
            return;
        }

        await RefreshCurrentValueAsync(false, cancellationToken);
        ResetCountdown();
    }

    private bool CanAutoRefresh()
    {
        return _details is not null && _details.Definition.IsEnabled;
    }

    private void DecrementRefreshCountdown()
    {
        if (_secondsUntilNextRefresh > 0)
        {
            _secondsUntilNextRefresh--;
        }
    }

    private bool ShouldRefreshCurrentValue()
    {
        return _secondsUntilNextRefresh == 0 &&
               !_isLoading &&
               !_isExecuting &&
               !_isAutoRefreshing;
    }

    private void StopAutoRefreshLoop()
    {
        if (_autoRefreshCts is null)
        {
            return;
        }

        _autoRefreshCts.Cancel();
        _autoRefreshCts.Dispose();
        _autoRefreshCts = null;
        _autoRefreshTask = null;
    }

    private int GetRefreshIntervalSeconds()
    {
        return Math.Max(1, _details?.Definition.CollectionIntervalSeconds ?? 60);
    }

    private void ResetCountdown()
    {
        _secondsUntilNextRefresh = GetRefreshIntervalSeconds();
    }

    private static Dictionary<string, string> ParseJsonDictionary(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            Dictionary<string, JsonElement>? rawDictionary =
                JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json);

            return rawDictionary?.ToDictionary(
                item => item.Key,
                item => item.Value.ValueKind == JsonValueKind.String
                    ? item.Value.GetString() ?? string.Empty
                    : item.Value.ToString(),
                StringComparer.OrdinalIgnoreCase) ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private string[] BuildHistoryChartLabels()
    {
        if (_historyTrendRecords.Length == 0)
        {
            return [];
        }

        if (_historyTrendRecords.Length <= 8)
        {
            return _historyTrendRecords
                .Select(item => item.CollectedAt.ToLocalTime().ToString("HH:mm:ss"))
                .ToArray();
        }

        int step = Math.Max(1, (int)Math.Ceiling((_historyTrendRecords.Length - 1) / 9d));

        return _historyTrendRecords
            .Select((item, index) => index == 0 || index == _historyTrendRecords.Length - 1 || index % step == 0
                ? item.CollectedAt.ToLocalTime().ToString("HH:mm")
                : string.Empty)
            .ToArray();
    }

    private static string FormatInterval(int intervalSeconds)
    {
        if (intervalSeconds >= 3600 && intervalSeconds % 3600 == 0)
        {
            return $"{intervalSeconds / 3600} 小时";
        }

        return intervalSeconds >= 60 && intervalSeconds % 60 == 0
            ? $"{intervalSeconds / 60} 分钟"
            : $"{intervalSeconds} 秒";
    }

    private static string ResolveUnit(string? unit)
    {
        return string.IsNullOrWhiteSpace(unit) ? string.Empty : unit.Trim();
    }

    private static string FormatRecordValue(CollectionDataRecordDto? record)
    {
        return record is null ? "--" : $"{record.Value:0.###} {ResolveUnit(record.Unit)}".Trim();
    }

    private static string FormatDateTime(DateTimeOffset? value)
    {
        return value?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "--";
    }

    private static string FormatJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return "{}";
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            return JsonSerializer.Serialize(document.RootElement, JsonSerializerOptions);
        }
        catch
        {
            return json;
        }
    }

    /// <summary>
    /// 节点运行状态取色：停用为琥珀，在线为绿，启用但未连上为警示。
    /// 按设计规范不用灰色表达业务状态。
    /// </summary>
    private static Color GetStatusColor(bool isEnabled, CollectionPointDto? collectionPoint)
    {
        if (!isEnabled)
        {
            return Color.Warning;
        }

        return collectionPoint?.CommunicationStatus == "在线" ? Color.Success : Color.Warning;
    }

    public async ValueTask DisposeAsync()
    {
        StopAutoRefreshLoop();

        if (_autoRefreshTask is not null)
        {
            try
            {
                await _autoRefreshTask;
            }
            catch (OperationCanceledException)
            {
            }
        }

        GC.SuppressFinalize(this);
    }
}
