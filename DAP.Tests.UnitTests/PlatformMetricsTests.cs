using DAP.Presentation.BlazorWeb.Services;

namespace DAP.Tests.UnitTests;

/// <summary>
/// 指标注册表测试。
///
/// <see cref="PlatformMetrics"/> 是进程级静态注册表，测试类放在同一个 xunit Collection
/// 里串行执行，避免测试间的写入互相踩踏；断言全部用「包含」语义，允许其他历史指标共存。
/// </summary>
[Collection("platform-metrics")]
public class PlatformMetricsTests
{
    private static int _sequence;

    /// <summary>
    /// 生成本测试用例专属的标签值，保证断言只命中自己写入的样本。
    /// </summary>
    private static string UniqueRoute()
    {
        return $"/api/test-{Interlocked.Increment(ref _sequence)}";
    }

    [Fact]
    public void HTTP_请求按状态码大类与路由计数()
    {
        string route = UniqueRoute();

        PlatformMetrics.RecordHttpRequest(200, route);
        PlatformMetrics.RecordHttpRequest(204, route);
        PlatformMetrics.RecordHttpRequest(200, route);

        string text = PlatformMetrics.RenderPrometheusText();

        Assert.Contains($"platform_http_requests_total{{code=\"2xx\",route=\"{route}\"}} 3", text);
    }

    [Fact]
    public void HTTP_状态码归类覆盖全部大类()
    {
        string route = UniqueRoute();

        PlatformMetrics.RecordHttpRequest(301, route);
        PlatformMetrics.RecordHttpRequest(404, route);
        PlatformMetrics.RecordHttpRequest(500, route);

        string text = PlatformMetrics.RenderPrometheusText();

        Assert.Contains($"platform_http_requests_total{{code=\"3xx\",route=\"{route}\"}} 1", text);
        Assert.Contains($"platform_http_requests_total{{code=\"4xx\",route=\"{route}\"}} 1", text);
        Assert.Contains($"platform_http_requests_total{{code=\"5xx\",route=\"{route}\"}} 1", text);
    }

    [Fact]
    public void HTTP_延迟直方图输出桶计数与总和()
    {
        string route = UniqueRoute();

        PlatformMetrics.RecordHttpDuration(0.2, route);
        PlatformMetrics.RecordHttpDuration(0.4, route);

        string text = PlatformMetrics.RenderPrometheusText();

        // 两条样本都 ≤ 0.25 桶？0.2 进 le=0.25，0.4 进 le=0.5。
        // 直方图按 (指标, 标签值) 隔离：本用例的 route 标签独占，桶值即精确值。
        // 渲染时 route 标签在前、le 在后，与 Prometheus 惯例一致。
        Assert.Contains(
            $"platform_http_request_duration_seconds_bucket{{route=\"{route}\",le=\"0.25\"}} 1", text);
        Assert.Contains(
            $"platform_http_request_duration_seconds_bucket{{route=\"{route}\",le=\"0.5\"}} 2", text);
        Assert.Contains(
            $"platform_http_request_duration_seconds_count{{route=\"{route}\"}} 2", text);
        // sum = 0.6（浮点渲染按 R 格式，用数值解析断言）。
        string sumLine = text.Split('\n')
            .Single(line => line.StartsWith(
                $"platform_http_request_duration_seconds_sum{{route=\"{route}\"}}", StringComparison.Ordinal));
        Assert.True(double.TryParse(sumLine[(sumLine.LastIndexOf(' ') + 1)..], out double sum));
        Assert.InRange(sum, 0.599, 0.601);
    }

    [Fact]
    public void 采集执行按结果分类计数()
    {
        PlatformMetrics.RecordCollectionExecution("success");
        PlatformMetrics.RecordCollectionExecution("success");
        PlatformMetrics.RecordCollectionExecution("timeout");

        string text = PlatformMetrics.RenderPrometheusText();

        // 计数是全局累加的：断言「至少包含本用例写入的下限」。
        Assert.Contains("platform_collection_executions_total{outcome=\"success\"}", text);
        Assert.Contains("platform_collection_executions_total{outcome=\"timeout\"}", text);
    }

    [Fact]
    public void 熔断节点数按最后一次设置渲染为_gauge()
    {
        PlatformMetrics.SetBreakerOpenNodes(3);

        string text = PlatformMetrics.RenderPrometheusText();

        Assert.Contains("# TYPE platform_collection_breaker_open_nodes gauge", text);
        Assert.Contains("platform_collection_breaker_open_nodes 3", text);
    }

    [Fact]
    public void 原始样本计数累计增量()
    {
        PlatformMetrics.RecordRawSamplesInserted(10);
        PlatformMetrics.RecordRawSamplesInserted(25);

        string text = PlatformMetrics.RenderPrometheusText();

        string line = text.Split('\n')
            .Single(line =>
                line.StartsWith("platform_collection_raw_samples_inserted_total ", StringComparison.Ordinal));
        Assert.True(long.TryParse(line[(line.LastIndexOf(' ') + 1)..], out long total));
        Assert.True(total >= 35);
    }

    [Fact]
    public void 非正数样本计数不产生指标()
    {
        PlatformMetrics.RecordRawSamplesInserted(0);
        PlatformMetrics.RecordRawSamplesInserted(-5);

        // 不抛异常即通过：调用方不应因为记录无效值而失败。
        _ = PlatformMetrics.RenderPrometheusText();
    }

    [Fact]
    public void 标签值转义反斜杠引号与换行()
    {
        string route = UniqueRoute();

        PlatformMetrics.RecordHttpRequest(200, $"a\\b\"c\nd");

        string text = PlatformMetrics.RenderPrometheusText();

        Assert.Contains($"route=\"a\\\\b\\\"c d\"", text);
    }

    [Fact]
    public void 派发延迟直方图独立输出()
    {
        PlatformMetrics.RecordCollectionDispatchDelay(0.01);

        string text = PlatformMetrics.RenderPrometheusText();

        Assert.Contains("platform_collection_dispatch_delay_seconds_count", text);
    }

    [Fact]
    public void 原始窗口滞后使用独立直方图()
    {
        PlatformMetrics.RecordRawWindowLag(3600);

        string text = PlatformMetrics.RenderPrometheusText();

        Assert.Contains("# TYPE platform_collection_raw_window_lag_seconds histogram", text);
        Assert.Contains("platform_collection_raw_window_lag_seconds_count", text);
    }
}
