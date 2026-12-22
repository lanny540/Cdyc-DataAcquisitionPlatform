using DAP.Core.Domain.Entities;
using DAP.Core.Domain.Services;
using DAP.Core.Shared.Contracts;
using DAP.Infrastructure.DataAccess.Repositories;

namespace DAP.Presentation.BlazorWeb.Services;

/// <summary>按类型注册的轮询采集执行器。</summary>
public interface IAcquisitionExecutor
{
    string AcquisitionType { get; }

    Task<ManagedDataExecutionResultDto> ExecuteAsync(ManagedDataDefinition definition, string executionMode,
        bool persistRecord, CancellationToken cancellationToken);
}

/// <summary>后台节点调试和采集入口。</summary>
public interface IManagedDataExecutionService
{
    Task<ManagedDataExecutionResultDto> DebugReadAsync(Guid id, CancellationToken cancellationToken = default);

    Task<ManagedDataExecutionResultDto> CollectAsync(Guid id, CancellationToken cancellationToken = default);
}

/// <summary>校验节点并按注册类型分派执行器。</summary>
public sealed class ManagedDataExecutionService(
    IManagedDataDefinitionRepository repository,
    IEnumerable<IAcquisitionExecutor> executors,
    ILogger<ManagedDataExecutionService> logger) : IManagedDataExecutionService
{
    private readonly Dictionary<string, IAcquisitionExecutor> _executors = executors.ToDictionary(
        executor => executor.AcquisitionType, StringComparer.OrdinalIgnoreCase);

    public Task<ManagedDataExecutionResultDto> DebugReadAsync(Guid id, CancellationToken cancellationToken = default) =>
        ExecuteAsync(id, false, cancellationToken);

    public Task<ManagedDataExecutionResultDto> CollectAsync(Guid id, CancellationToken cancellationToken = default) =>
        ExecuteAsync(id, true, cancellationToken);

    private async Task<ManagedDataExecutionResultDto> ExecuteAsync(Guid id, bool persist,
        CancellationToken cancellationToken)
    {
        ManagedDataDefinition definition = await repository.GetByIdAsync(id, cancellationToken)
            ?? throw new InvalidOperationException("指定的后台数据定义不存在。");
        string mode = persist ? "Collect" : "DebugRead";
        if (persist && (!definition.IsEnabled || definition.CollectionPointId is null))
        {
            return Failure(definition, mode, definition.IsEnabled
                ? "采集节点尚未绑定点位，无法执行采集入库。"
                : "当前数据定义已停用，无法执行采集入库。");
        }

        if (!_executors.TryGetValue(definition.AcquisitionType.Trim(), out IAcquisitionExecutor? executor))
        {
            return Failure(definition, mode, $"采集方式 {definition.AcquisitionType} 的执行器暂未实现。");
        }

        try
        {
            return await executor.ExecuteAsync(definition, mode, persist, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failure(definition, mode, "采集服务器响应超时，请检查网络连通性或调大超时配置。");
        }
        catch (CollectionDataRejectedException ex)
        {
            return Failure(definition, mode, ex.UserMessage);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "执行后台数据定义 {Code} 失败。", definition.Code);
            return Failure(definition, mode, ex is HttpRequestException
                ? "无法连接采集服务器，请检查网络连通性与服务器地址配置。"
                : "采集执行失败，请查看服务端日志。");
        }
    }

    internal static ManagedDataExecutionResultDto Failure(ManagedDataDefinition definition, string mode, string message)
    {
        return new ManagedDataExecutionResultDto(definition.Id, definition.Code, definition.Name,
            definition.AcquisitionType, mode, false, definition.AcquisitionType, string.Empty,
            definition.Identifier, null, definition.Unit, null, "{}", message, DateTimeOffset.UtcNow, null, message);
    }
}
