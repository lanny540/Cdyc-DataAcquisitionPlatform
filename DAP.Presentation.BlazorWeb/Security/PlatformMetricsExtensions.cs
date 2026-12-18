using System.Diagnostics;
using DAP.Presentation.BlazorWeb.Services;
using Microsoft.AspNetCore.Routing;

namespace DAP.Presentation.BlazorWeb.Security;

/// <summary>
/// HTTP 黄金指标记录中间件：请求数（按状态码大类 × 路由模板）与延迟直方图。
///
/// 路由标签取 <see cref="RouteEndpoint"/> 的路由模板而非原始路径：
/// 模板天然低基数（/api/managed-data-definitions/{id} 只有一个标签值），
/// 原始路径的标签会随资源数量无限增长，最终拖垮 Prometheus。
///
/// 刻意不记录的请求：静态资产与 Blazor 电路（/_*，预压缩协商、量大、无监控价值）、
/// 探针与指标端点自身（避免抓取风暴把 http 指标打爆、以及自我指涉的误导）。
/// </summary>
public sealed class PlatformHttpMetricsMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        long started = Stopwatch.GetTimestamp();

        try
        {
            await next(context);
        }
        finally
        {
            string? route = ResolveRoute(context);

            if (route is not null)
            {
                double elapsed = Stopwatch.GetElapsedTime(started).TotalSeconds;
                PlatformMetrics.RecordHttpRequest(context.Response.StatusCode, route);
                PlatformMetrics.RecordHttpDuration(elapsed, route);
            }
        }
    }

    private static string? ResolveRoute(HttpContext context)
    {
        string path = context.Request.Path.Value ?? "/";

        if (path.StartsWith("/_", StringComparison.Ordinal)
            || path.StartsWith("/health", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/metrics", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (context.GetEndpoint() is RouteEndpoint endpoint)
        {
            return endpoint.RoutePattern.RawText is { Length: > 0 } raw ? raw : "unmatched";
        }

        return "unmatched";
    }
}

/// <summary>
/// 指标相关管道与端点挂载扩展。
/// </summary>
public static class PlatformMetricsExtensions
{
    /// <summary>
    /// 注册 HTTP 指标记录中间件。应放在转发头还原之后（计时从本机视角开始即可，
    /// 位置影响不大），在认证网关之前——401/403 也属于需要观测的请求结果。
    /// </summary>
    /// <param name="app">应用构建器。</param>
    /// <returns>当前应用构建器。</returns>
    public static IApplicationBuilder UsePlatformHttpMetrics(this IApplicationBuilder app)
    {
        return app.UseMiddleware<PlatformHttpMetricsMiddleware>();
    }
}

/// <summary>
/// 指标暴露端点（Prometheus 抓取格式）。
///
/// 匿名可达（认证网关豁免清单内），**仅限内网抓取**：文本里只有聚合数字，
/// 不含业务数据与账号信息；若部署到公网，请在反向代理上限制来源 IP。
/// </summary>
public static class PlatformMetricsEndpoints
{
    /// <summary>
    /// 映射 <c>/metrics</c> 端点。
    /// </summary>
    /// <param name="endpoints">端点路由构建器。</param>
    /// <returns>当前端点路由构建器。</returns>
    public static IEndpointRouteBuilder MapPlatformMetricsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/metrics", () => Results.Text(
                PlatformMetrics.RenderPrometheusText(),
                "text/plain; version=0.0.4; charset=utf-8"))
            .AllowAnonymous()
            .WithName("GetPlatformMetrics")
            .WithTags("Metrics");

        return endpoints;
    }
}
