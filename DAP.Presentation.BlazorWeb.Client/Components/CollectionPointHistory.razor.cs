using DAP.Core.Shared.Contracts;
using Microsoft.AspNetCore.Components;

namespace DAP.Presentation.BlazorWeb.Client.Components;

public partial class CollectionPointHistory
{
    private static readonly TimeSpan SiteOffset = TimeSpan.FromHours(8);

    [Inject] private IPlatformApiClient Api { get; set; } = null!;
    [Parameter] [EditorRequired] public CollectionDataRecordDto Point { get; set; } = null!;
    [Parameter] public string? DomainCode { get; set; }
    [Parameter] public EventCallback Close { get; set; }

    private DateTime? _startDate;
    private DateTime? _endDate;
    private CollectionHistoryQuery? _query;
    private CollectionHistoryPage? _result;
    private bool _busy;
    private string? _error;

    private int TotalPages => (int)Math.Ceiling((_result?.TotalCount ?? 0) / (double)CollectionHistoryQuery.PageSize);

    protected override Task OnInitializedAsync()
    {
        _endDate = Point.CollectedAt.ToOffset(SiteOffset).Date;
        _startDate = _endDate;
        return SearchAsync();
    }

    private Task SearchAsync()
    {
        if (_startDate is not { } start || _endDate is not { } end || start.Year <= 1 ||
            end.Date == DateTime.MaxValue.Date || end.Date < start.Date || (end.Date - start.Date).Days >= 31)
        {
            _result = null;
            _query = null;
            _error = "请选择有效的起止日期，单次最多查询 31 天。";
            return Task.CompletedTask;
        }

        return LoadAsync(new CollectionHistoryQuery(Point.CollectionPointId,
            AtSiteMidnight(start), AtSiteMidnight(end.Date.AddDays(1)),
            DomainCode: DomainCode));
    }

    private Task ChangePageAsync(int page)
    {
        return _query is { } query ? LoadAsync(query with { Page = page }) : Task.CompletedTask;
    }

    private async Task LoadAsync(CollectionHistoryQuery query)
    {
        _busy = true;
        _error = null;
        try
        {
            _result = await Api.GetCollectionHistoryAsync(query);
            _query = query;
        }
        catch (Exception ex)
        {
            _result = null;
            _query = null;
            _error = ex is CollectionDataAccessException
                ? UserFacingErrors.Describe(ex)
                : $"采集历史加载失败：{UserFacingErrors.Describe(ex)}";
        }
        finally
        {
            _busy = false;
        }
    }

    private static string FormatTime(DateTimeOffset time)
    {
        return time.ToOffset(SiteOffset).ToString("yyyy-MM-dd HH:mm:ss");
    }

    private static DateTimeOffset AtSiteMidnight(DateTime date)
    {
        return new DateTimeOffset(DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified), SiteOffset);
    }
}
