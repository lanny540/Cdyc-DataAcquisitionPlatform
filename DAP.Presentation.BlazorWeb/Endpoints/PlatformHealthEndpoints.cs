using DAP.Infrastructure.DataAccess.Persistence;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace DAP.Presentation.BlazorWeb.Endpoints;

/// <summary>
/// 平台健康检查端点。
///
/// 两个探针口径不同，部署时不要混用：
/// <list type="bullet">
/// <item><c>/health</c>——存活探针（liveness）：只要进程还能响应就返回 200，
/// 供容器编排重启判定。挂 PG 检查会让「数据库抖动」被误判成「进程死亡」，造成雪崩重启。</item>
/// <item><c>/health/ready</c>——就绪探针（readiness）：额外探测数据库连通，
/// 供负载均衡在 PG 不可用时把本实例摘出轮询，而不是把流量打给一个必然 500 的节点。</item>
/// </list>
///
/// 两个路径都在 <see cref="Security.PlatformAuthenticationExtensions"/> 的匿名豁免清单内
/// （探针不带登录 Cookie）；限流只对凭据端点生效，探针不受影响。
/// </summary>
public static class PlatformHealthEndpoints
{
    /// <summary>
    /// 数据库就绪检查的标签。
    /// </summary>
    public const string ReadyTag = "ready";

    /// <summary>
    /// 注册健康检查。
    /// </summary>
    /// <param name="services">服务集合。</param>
    /// <returns>当前服务集合。</returns>
    public static IServiceCollection AddPlatformHealthChecks(this IServiceCollection services)
    {
        services.AddHealthChecks()
            .AddCheck<DatabaseReadyHealthCheck>(
                "database",
                tags: [ReadyTag]);
        return services;
    }

    /// <summary>
    /// 映射健康检查端点。
    /// </summary>
    /// <param name="endpoints">端点路由构建器。</param>
    /// <returns>当前端点路由构建器。</returns>
    public static IEndpointRouteBuilder MapPlatformHealthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapHealthChecks("/health", new HealthCheckOptions
        {
            // 存活探针不执行任何检查：进程能应答即存活。
            Predicate = _ => false
        });

        endpoints.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            // 就绪探针只跑挂了 ready 标签的检查（当前为数据库连通）。
            Predicate = check => check.Tags.Contains(ReadyTag)
        });

        return endpoints;
    }

    /// <summary>
    /// 数据库就绪检查：探测平台数据库连通性。
    ///
    /// 失败时返回 Degraded 而不是 Unhealthy：单次连接失败可能是瞬时抖动（网络闪断、
    /// 连接池冷启动），负载均衡摘除节点是保守动作，持续不可达会在连续探测中自然暴露。
    /// </summary>
    private sealed class DatabaseReadyHealthCheck(DataAcquisitionPlatformDbContext dbContext)
        : IHealthCheck
    {
        public async Task<HealthCheckResult> CheckHealthAsync(
            HealthCheckContext context,
            CancellationToken cancellationToken = default)
        {
            // 刻意用短超时的探测而不是完整查询：就绪探针要快（亚秒级），
            // 否则 PG 慢的时候探针自己先超时，负载均衡看到的是探针超时而非数据库状态。
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));

            try
            {
                bool canConnect = await dbContext.Database.CanConnectAsync(timeout.Token);

                return canConnect
                    ? HealthCheckResult.Healthy("平台数据库可连通。")
                    : HealthCheckResult.Degraded("平台数据库当前不可连接。");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return HealthCheckResult.Degraded("平台数据库探测超时（2 秒）。");
            }
            catch (Exception ex)
            {
                return HealthCheckResult.Degraded($"平台数据库探测失败：{ex.GetType().Name}");
            }
        }
    }
}
