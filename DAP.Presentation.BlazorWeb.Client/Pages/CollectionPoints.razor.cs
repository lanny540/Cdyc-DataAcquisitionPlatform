using DAP.Core.Shared.Contracts;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace DAP.Presentation.BlazorWeb.Client.Pages;

/// <summary>
/// 表示采集点管理页面的交互逻辑。编辑器为整页视图（非弹层）：列表与表单在同一页面上切换。
/// </summary>
public partial class CollectionPoints
{
    [Inject] private IPlatformApiClient PlatformApiClient { get; set; } = null!;

    private readonly List<CollectionPointDto> _collectionPoints = [];
    private IReadOnlyList<AdminDomainDto> _domains = [];
    private HashSet<Guid> _enabledDomainIds = [];
    private DomainFilters _draftFilters;
    private DomainFilters _appliedFilters;
    private int _currentPage;
    private bool _pointsLoaded;
    private bool _domainsLoaded;
    private Guid _ownerDomainId;
    private IReadOnlyCollection<Guid> _sharedDomainIds = [];
    private Guid? _editingId;
    private string _code = string.Empty;
    private string _name = string.Empty;
    private string _protocol = "Modbus TCP";
    private string _endpoint = string.Empty;
    private bool _isEnabled = true;
    private bool _isLoading;
    private bool _isDeleting;
    private bool _isEditorOpen;
    private bool _isDeleteConfirmOpen;
    private string? _message;
    private Severity _messageSeverity = Severity.Info;
    private CollectionPointDto? _pendingDeletePoint;

    private IReadOnlyList<CollectionPointDto> FilteredPoints => !_domainsLoaded || _appliedFilters == default
        ? _collectionPoints
        : _collectionPoints.Where(MatchesFilters).ToArray();

    private bool MatchesFilters(CollectionPointDto point)
    {
        return (_appliedFilters.OwnerId is not { } ownerId || point.OwnerDomainId == ownerId) &&
               (_appliedFilters.SharedId is not { } sharedId || point.SharedDomainIds?.Contains(sharedId) == true) &&
               (!_appliedFilters.NoVisibleDomain || !HasVisibleDomain(point));
    }

    private bool HasVisibleDomain(CollectionPointDto point)
    {
        return (point.OwnerDomainId is { } ownerId && _enabledDomainIds.Contains(ownerId)) ||
               point.SharedDomainIds?.Any(_enabledDomainIds.Contains) == true;
    }

    private void ApplyFilters()
    {
        _appliedFilters = _draftFilters;
        _currentPage = 0;
    }

    private void ClearFilters()
    {
        _draftFilters = default;
        ApplyFilters();
    }

    private record struct DomainFilters(Guid? OwnerId, Guid? SharedId, bool NoVisibleDomain);

    private int EnabledCollectionPointCount => _collectionPoints.Count(point => point.IsEnabled);

    private int OnlineCollectionPointCount => _collectionPoints.Count(point =>
        string.Equals(point.CommunicationStatus, "在线", StringComparison.Ordinal));

    private string EditorTitle => _editingId.HasValue ? "编辑采集点" : "新增采集点";

    private string EditorDescription => _editingId.HasValue
        ? "在整页表单中直接修改采集点关键配置，保存后立即回写到服务端。"
        : "在整页表单中录入新的采集点信息，创建完成后会同步刷新列表。";

    private string SaveButtonText => _editingId.HasValue ? "保存更改" : "创建采集点";

    /// <inheritdoc />
    protected override async Task OnInitializedAsync()
    {
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _isLoading = true;
        _pointsLoaded = false;
        _currentPage = 0;
        _message = null;

        try
        {
            _collectionPoints.Clear();
            _collectionPoints.AddRange(await PlatformApiClient.GetCollectionPointsAsync());
            _pointsLoaded = true;
            await LoadDomainsAsync();
        }
        catch (Exception ex)
        {
            _message = $"采集点列表加载失败：{UserFacingErrors.Describe(ex)}";
            _messageSeverity = Severity.Warning;
        }
        finally
        {
            _isLoading = false;
        }
    }

    private async Task LoadDomainsAsync()
    {
        try
        {
            _domains = (await PlatformApiClient.GetAdminDomainsAsync()).Where(domain => !domain.IsSystem).ToArray();
            _enabledDomainIds = _domains.Where(domain => domain.IsEnabled).Select(domain => domain.Id).ToHashSet();
            _draftFilters = RemoveMissingDomains(_draftFilters);
            _appliedFilters = RemoveMissingDomains(_appliedFilters);
            _domainsLoaded = true;
        }
        catch (Exception ex)
        {
            _domainsLoaded = false;
            ClearFilters();
            _message = $"职能域加载失败，暂不能筛选或修改授权：{UserFacingErrors.Describe(ex)}";
            _messageSeverity = Severity.Warning;
        }
    }

    private DomainFilters RemoveMissingDomains(DomainFilters filters)
    {
        return filters with
        {
            OwnerId = _domains.Any(domain => domain.Id == filters.OwnerId) ? filters.OwnerId : null,
            SharedId = _domains.Any(domain => domain.Id == filters.SharedId) ? filters.SharedId : null
        };
    }

    private static string DomainLabel(AdminDomainDto domain)
    {
        return domain.IsEnabled ? domain.Name : $"{domain.Name}（已停用）";
    }

    private string DescribeOwnerDomain(CollectionPointDto point)
    {
        return _domains.FirstOrDefault(domain => domain.Id == point.OwnerDomainId) is { } domain && _domainsLoaded
            ? DomainLabel(domain)
            : point.OwnerDomainName ?? "未分配";
    }

    private async Task EditAsync(CollectionPointDto point)
    {
        _editingId = point.Id;
        _code = point.Code;
        _name = point.Name;
        _protocol = point.Protocol;
        _endpoint = point.Endpoint;
        _isEnabled = point.IsEnabled;
        _ownerDomainId = point.OwnerDomainId ?? Guid.Empty;
        _sharedDomainIds = point.SharedDomainIds ?? [];
        _message = $"已载入采集点 {point.Code}，可以直接编辑后保存。";
        _messageSeverity = Severity.Info;
        _isEditorOpen = true;
        await InvokeAsync(StateHasChanged);
    }

    private async Task SaveAsync()
    {
        if (string.IsNullOrWhiteSpace(_code) ||
            string.IsNullOrWhiteSpace(_name) ||
            string.IsNullOrWhiteSpace(_protocol) ||
            string.IsNullOrWhiteSpace(_endpoint))
        {
            _message = "编码、名称、协议和端点不能为空。";
            _messageSeverity = Severity.Warning;
            return;
        }

        try
        {
            CollectionPointUpsertRequest request = new(
                _editingId,
                _code,
                _name,
                _protocol,
                _endpoint,
                _isEnabled,
                "Server",
                _domainsLoaded ? _ownerDomainId : null,
                _domainsLoaded ? _sharedDomainIds : null);

            await PlatformApiClient.UpsertCollectionPointAsync(request);
            _message = $"采集点 {_code} 已保存到服务端。";
            _messageSeverity = Severity.Success;
            _isEditorOpen = false;
            ResetEditor();
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _message = $"采集点保存失败：{UserFacingErrors.Describe(ex)}";
            _messageSeverity = Severity.Error;
        }
    }

    private void RequestDelete(CollectionPointDto point)
    {
        _pendingDeletePoint = point;
        _isDeleteConfirmOpen = true;
    }

    private void CancelDelete()
    {
        if (_isDeleting)
        {
            return;
        }

        _pendingDeletePoint = null;
        _isDeleteConfirmOpen = false;
    }

    private async Task ConfirmDeleteAsync()
    {
        if (_pendingDeletePoint is null)
        {
            return;
        }

        CollectionPointDto point = _pendingDeletePoint;
        _isDeleting = true;

        try
        {
            bool deleted = await PlatformApiClient.DeleteCollectionPointAsync(point.Id);
            if (!deleted)
            {
                _message = $"采集点 {point.Code} 不存在或已被删除。";
                _messageSeverity = Severity.Warning;
                return;
            }

            if (_editingId == point.Id)
            {
                ResetEditor();
            }

            _message = $"采集点 {point.Code} 已从服务端删除。";
            _messageSeverity = Severity.Success;
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _message = $"采集点删除失败：{UserFacingErrors.Describe(ex)}";
            _messageSeverity = Severity.Error;
        }
        finally
        {
            _isDeleting = false;
            _pendingDeletePoint = null;
            _isDeleteConfirmOpen = false;
        }
    }

    private void ResetEditor()
    {
        _editingId = null;
        _code = string.Empty;
        _name = string.Empty;
        _protocol = "Modbus TCP";
        _endpoint = string.Empty;
        _isEnabled = true;
        _ownerDomainId = Guid.Empty;
        _sharedDomainIds = [];
    }

    private string DescribeSharedDomains(CollectionPointDto point)
    {
        return !_domainsLoaded
            ? $"共享给 {point.SharedDomainIds?.Count ?? 0} 个职能域"
            : string.Join("、", _domains.Where(domain => point.SharedDomainIds?.Contains(domain.Id) == true)
                .Select(DomainLabel));
    }

    private void OpenCreateEditor()
    {
        ResetEditor();
        _message = null;
        _isEditorOpen = true;
    }

    private void CancelEditor()
    {
        ResetEditor();
        _isEditorOpen = false;
    }
}
