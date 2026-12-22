using DAP.Core.Shared.Catalog;
using DAP.Core.Shared.Contracts;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace DAP.Presentation.BlazorWeb.Client.Pages;

/// <summary>
/// 实时采集数据页的交互逻辑。
///
/// 与桌面端同名页面同源：数据来自同一个 <c>/api/collection-data</c> 接口，
/// 条数档位（50/100/200/500）与刷新频率（30 秒 / 1 / 3 / 5 分钟）保持一致，
/// 现场在两端看到的读数口径不会出现差异。
/// </summary>
public partial class CollectionData
{
    /// <summary>
    /// 可选返回条数。上限 500 与服务端 <c>ingest/query</c> 的夹取范围一致。
    /// </summary>
    private static readonly int[] LimitOptions = [50, 100, 200, 500];

    [Inject] private IPlatformApiClient PlatformApiClient { get; set; } = null!;
    [Inject] private NavigationManager Navigation { get; set; } = null!;

    private CollectionDataRecordDto[] _records = [];
    private CollectionDataRecordDto? _historyPoint;
    private string? _domainCode;
    private int _scopeVersion;
    private bool _showRecent;

    /// <summary>
    /// 当前返回条数。
    /// </summary>
    private int _limit = 100;

    /// <summary>
    /// 首载遮罩。
    /// </summary>
    private bool _isLoading = true;

    /// <summary>
    /// 静默刷新中：不换遮罩，只显示控制条上的一枚小型进度圈。
    /// </summary>
    private bool _isRefreshing;

    /// <summary>
    /// 自动刷新开关。实时页默认开启：这页的存在意义就是盯现场读数，
    /// 与能耗页「默认关闭」的取舍不同。
    /// </summary>
    private bool _autoRefreshEnabled = true;

    /// <summary>
    /// 自动刷新间隔（秒），默认 1 分钟。
    /// </summary>
    private int _refreshIntervalSeconds = 60;

    /// <summary>
    /// 最近一次成功加载时间，用于「数据截至 HH:mm:ss」。
    /// </summary>
    private DateTimeOffset? _lastUpdatedAt;

    private string? _message;
    private Severity _messageSeverity = Severity.Info;

    /// <summary>
    /// DTO 集合声明为 IReadOnlyList，表格与计数统一用数组。
    /// </summary>
    private CollectionDataRecordDto[] Records => _records;

    private string SummaryText => Records.Length == 0
        ? "暂无采集记录"
        : $"共 {Records.Length} 条记录";

    private string LatestCollectedText => Records.Length == 0
        ? "--"
        : FormatCollectedAt(Records[0].CollectedAt);

    protected override async Task OnParametersSetAsync()
    {
        string path = Navigation.ToBaseRelativePath(Navigation.Uri).Split('?', '#')[0].TrimEnd('/');
        string domain = path.ToLowerInvariant() switch
        {
            "printing-collection-data" => AuthorizationCatalog.BanknotePrintingDomain,
            "energy-collection-data" => AuthorizationCatalog.EnergyDomain,
            _ => AuthorizationCatalog.BanknotePaperDomain
        };
        if (_domainCode == domain)
        {
            return;
        }

        _scopeVersion++;
        _domainCode = domain;
        _historyPoint = null;
        _records = [];
        _lastUpdatedAt = null;
        _isRefreshing = false;
        await LoadAsync();
    }

    /// <summary>
    /// 首载与手动刷新：整页遮罩，失败时清空表格。
    /// </summary>
    private Task LoadAsync()
    {
        return LoadInternalAsync(false);
    }

    /// <summary>
    /// 定时刷新不换遮罩；临时故障保留读数，权限被拒则清空。
    /// </summary>
    private Task RefreshSilentlyAsync()
    {
        return LoadInternalAsync(true);
    }

    /// <param name="silent">true 表示定时触发的静默刷新。</param>
    private async Task LoadInternalAsync(bool silent)
    {
        int scopeVersion = _scopeVersion;
        // 首载未结束时定时器可能已经跑到第一拍：两个请求并行会互相覆盖结果。
        if (silent && (_isLoading || _isRefreshing))
        {
            return;
        }

        if (silent)
        {
            _isRefreshing = true;
        }
        else
        {
            _isLoading = true;
            _message = null;
        }

        try
        {
            IReadOnlyList<CollectionDataRecordDto> records =
                await PlatformApiClient.GetCollectionDataAsync(_limit, domainCode: _domainCode, recent: _showRecent);

            if (scopeVersion != _scopeVersion)
            {
                return;
            }

            _records = records
                .OrderByDescending(item => item.CollectedAt)
                .ToArray();

            _lastUpdatedAt = DateTimeOffset.Now;
            _message = null;
        }
        catch (Exception ex)
        {
            if (scopeVersion != _scopeVersion)
            {
                return;
            }

            ApplyLoadFailure(ex, silent);
        }
        finally
        {
            if (scopeVersion == _scopeVersion && silent)
            {
                _isRefreshing = false;
            }
            else if (scopeVersion == _scopeVersion)
            {
                _isLoading = false;
            }
        }
    }

    private void ApplyLoadFailure(Exception exception, bool silent)
    {
        bool denied = exception is CollectionDataAccessException;
        bool keepRecords = silent && !denied && Records.Length > 0;
        string reason = UserFacingErrors.Describe(exception);
        _message = denied
            ? reason
            : keepRecords
                ? $"自动刷新失败，暂显示上次记录：{reason}"
                : $"采集记录加载失败：{reason}";
        _messageSeverity = denied || keepRecords ? Severity.Warning : Severity.Error;

        if (!keepRecords)
        {
            _records = [];
            _lastUpdatedAt = null;
        }
    }

    private async Task CloseHistoryAsync()
    {
        _scopeVersion++;
        _isRefreshing = false;
        _historyPoint = null;
        _records = [];
        _lastUpdatedAt = null;
        await LoadAsync();
    }

    private async Task OnLimitChangedAsync(int value)
    {
        _limit = value;
        await LoadAsync();
    }

    private async Task SetRecentAsync(bool recent)
    {
        if (_showRecent == recent)
        {
            return;
        }

        _showRecent = recent;
        _records = [];
        _lastUpdatedAt = null;
        await LoadAsync();
    }

    /// <summary>
    /// 采集时间统一按本地时区展示：服务端存的是带偏移的时间戳，
    /// 现场核对读数时不希望看到 UTC。
    /// </summary>
    private static string FormatCollectedAt(DateTimeOffset collectedAt)
    {
        return collectedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    }

    /// <summary>
    /// 与桌面端一致：超过一千用千分位整数，否则保留两位小数。
    /// </summary>
    private static string FormatValue(decimal value)
    {
        return value >= 1000m
            ? value.ToString("N0")
            : value.ToString("0.##");
    }
}
