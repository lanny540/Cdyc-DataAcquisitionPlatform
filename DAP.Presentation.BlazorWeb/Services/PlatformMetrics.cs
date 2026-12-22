using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace DAP.Presentation.BlazorWeb.Services;

/// <summary>
/// 进程内轻量指标注册表，输出 Prometheus 文本格式（<c>/metrics</c> 端点消费）。
///
/// 为什么不用 OpenTelemetry exporter：官方 Prometheus 导出器长期处于 beta，
/// 而本项目内网单实例部署，指标的采集面就两个——HTTP 黄金指标与采集业务指标。
/// 自建注册表零外部依赖、零 beta 风险，Prometheus/Grafana 抓取格式完全兼容。
///
/// 使用约束（防止指标系统自己变成故障源）：
/// <list type="bullet">
/// <item>标签值必须是**低基数**集合：路由用模板（/api/x/{id}）而不是原始路径，
/// 状态码归类为 2xx/3xx/4xx/5xx，否则标签组合数随请求无限增长。</item>
/// <item>所有记录路径无异常抛出、不分配大对象：计数走 Interlocked，直方图锁内只累加数组。</item>
/// <item>注册表是静态全局：随进程生命周期，重启即清零——Prometheus 的 rate() 函数
/// 在计数器重置时会自动处理，无需持久化。</item>
/// </list>
/// </summary>
public static class PlatformMetrics
{
    private const string HttpRequestsName = "platform_http_requests_total";
    private const string HttpDurationName = "platform_http_request_duration_seconds";
    private const string CollectionExecutionsName = "platform_collection_executions_total";
    private const string CollectionDurationName = "platform_collection_execution_duration_seconds";
    private const string CollectionDispatchDelayName = "platform_collection_dispatch_delay_seconds";
    private const string RawWindowLagName = "platform_collection_raw_window_lag_seconds";
    private const string RawSamplesName = "platform_collection_raw_samples_inserted_total";
    private const string BreakerOpenName = "platform_collection_breaker_open_nodes";

    /// <summary>HTTP 请求延迟桶（秒）：覆盖内网接口 5ms 到慢端点 10s。</summary>
    private static readonly double[] HttpDurationBuckets = [0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10];

    /// <summary>采集执行耗时桶（秒）：覆盖单点读取到整窗原始回补 120s。</summary>
    private static readonly double[] CollectionDurationBuckets = [0.05, 0.1, 0.25, 0.5, 1, 2, 5, 10, 30, 60, 120];
    private static readonly double[] RawWindowLagBuckets = [5, 15, 30, 60, 300, 900, 3600, 21600, 86400, 604800];

    private static readonly ConcurrentDictionary<string, long> Counters = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, HistogramState> Histograms = new(StringComparer.Ordinal);
    private static long _breakerOpenNodes;

    /// <summary>
    /// 记录一次 HTTP 请求完成（按状态码大类与路由模板）。
    /// </summary>
    /// <param name="statusCode">响应状态码。</param>
    /// <param name="route">路由模板（低基数）；无法解析时传 "unmatched"。</param>
    public static void RecordHttpRequest(int statusCode, string route)
    {
        string code = StatusCodeClass(statusCode);
        IncrementCounter(HttpRequestsName, $"code=\"{code}\",route=\"{EscapeLabel(route)}\"");
    }

    /// <summary>
    /// 记录一次 HTTP 请求耗时（秒）。
    /// </summary>
    /// <param name="seconds">耗时。</param>
    /// <param name="route">路由模板（低基数）。</param>
    public static void RecordHttpDuration(double seconds, string route)
    {
        ObserveHistogram(HttpDurationName, HttpDurationBuckets, seconds, $"route=\"{EscapeLabel(route)}\"");
    }

    /// <summary>
    /// 记录一次采集执行结果。
    /// </summary>
    /// <param name="outcome">结果：success / failure / timeout / breaker-skipped。</param>
    public static void RecordCollectionExecution(string outcome)
    {
        IncrementCounter(CollectionExecutionsName, $"outcome=\"{EscapeLabel(outcome)}\"");
    }

    /// <summary>
    /// 记录一次采集执行耗时（秒）。
    /// </summary>
    /// <param name="seconds">耗时。</param>
    public static void RecordCollectionExecutionDuration(double seconds)
    {
        ObserveHistogram(CollectionDurationName, CollectionDurationBuckets, seconds);
    }

    /// <summary>
    /// 记录一次派发延迟（秒）：从应执行时刻到实际开始执行的等待。
    /// 持续偏高说明调度器积压（源并发不够或扫描周期过长）。
    /// </summary>
    /// <param name="seconds">延迟。</param>
    public static void RecordCollectionDispatchDelay(double seconds)
    {
        ObserveHistogram(CollectionDispatchDelayName, HttpDurationBuckets, seconds);
    }

    /// <summary>记录已完成原始窗口终点相对于当前时间的滞后，不代表失败节点的当前积压。</summary>
    public static void RecordRawWindowLag(double seconds)
    {
        ObserveHistogram(RawWindowLagName, RawWindowLagBuckets, Math.Max(0, seconds));
    }

    /// <summary>
    /// 记录一页原始数据新入库的样本数。
    /// </summary>
    /// <param name="count">新增样本数。</param>
    public static void RecordRawSamplesInserted(int count)
    {
        if (count <= 0)
        {
            return;
        }

        Counters.AddOrUpdate(RawSamplesName, (long)count, (_, current) => current + count);
    }

    /// <summary>
    /// 更新当前处于熔断隔离状态的节点数（gauge）。
    /// </summary>
    /// <param name="count">熔断节点数。</param>
    public static void SetBreakerOpenNodes(int count)
    {
        Volatile.Write(ref _breakerOpenNodes, Math.Max(0, count));
    }

    /// <summary>
    /// 渲染当前全部指标的 Prometheus 文本格式（exposition format v0.0.4）。
    /// </summary>
    /// <returns>文本内容。</returns>
    public static string RenderPrometheusText()
    {
        StringBuilder builder = new(4096);

        RenderCounters(builder);
        RenderHistograms(builder);
        RenderGauge(builder, BreakerOpenName, "当前处于熔断隔离的采集节点数。", Volatile.Read(ref _breakerOpenNodes));

        return builder.ToString();
    }

    private static void RenderCounters(StringBuilder builder)
    {
        foreach (IGrouping<string, KeyValuePair<string, long>> metric in Counters
                     .GroupBy(item => MetricName(item.Key), StringComparer.Ordinal)
                     .OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            builder.Append("# TYPE ").Append(metric.Key).Append(" counter\n");

            foreach (KeyValuePair<string, long> sample in metric.OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                builder.Append(sample.Key).Append(' ').Append(sample.Value.ToString(CultureInfo.InvariantCulture))
                    .Append('\n');
            }
        }
    }

    private static void RenderHistograms(StringBuilder builder)
    {
        foreach (KeyValuePair<string, HistogramState> entry in Histograms.OrderBy(item => item.Key,
                     StringComparer.Ordinal))
        {
            string name = MetricName(entry.Key);
            string labels = LabelPart(entry.Key);
            HistogramState state = entry.Value;
            double[] buckets = state.Buckets;
            long cumulative = 0;

            builder.Append("# TYPE ").Append(name).Append(" histogram\n");

            for (int index = 0; index < buckets.Length; index++)
            {
                cumulative += Volatile.Read(ref state.BucketCounts[index]);
                // 默认 ToString 是最短往返表示（0.005 而不是 0.0050000000000000001），
                // G17 会把 double 的二进制误差整串带出来，标签里没法看。
                string upperBound = index == buckets.Length - 1 && buckets[index] == double.PositiveInfinity
                    ? "+Inf"
                    : buckets[index].ToString(CultureInfo.InvariantCulture);
                builder.Append(name).Append("_bucket{").Append(labels);
                if (labels.Length > 0)
                {
                    builder.Append(',');
                }

                builder.Append("le=\"").Append(upperBound).Append("\"} ")
                    .Append(cumulative.ToString(CultureInfo.InvariantCulture)).Append('\n');
            }

            builder.Append(name).Append("_count");
            AppendLabelsIfAny(builder, labels);
            builder.Append(' ').Append(Volatile.Read(ref state.Count).ToString(CultureInfo.InvariantCulture))
                .Append('\n');
            builder.Append(name).Append("_sum");
            AppendLabelsIfAny(builder, labels);
            builder.Append(' ')
                .Append((Interlocked.Read(ref state.SumTicks) / 1_000_000_000d).ToString("R",
                    CultureInfo.InvariantCulture))
                .Append('\n');
        }
    }

    private static void RenderGauge(StringBuilder builder, string name, string help, long value)
    {
        builder.Append("# HELP ").Append(name).Append(' ').Append(help).Append('\n');
        builder.Append("# TYPE ").Append(name).Append(" gauge\n");
        builder.Append(name).Append(' ').Append(value.ToString(CultureInfo.InvariantCulture)).Append('\n');
    }

    private static void AppendLabelsIfAny(StringBuilder builder, string labels)
    {
        if (labels.Length > 0)
        {
            builder.Append('{').Append(labels).Append('}');
        }
    }

    private static void IncrementCounter(string name, string labels)
    {
        Counters.AddOrUpdate(Key(name, labels), 1L, (_, current) => current + 1);
    }

    private static void ObserveHistogram(string name, double[] buckets, double seconds, string labels = "")
    {
        HistogramState state = Histograms.GetOrAdd(Key(name, labels), _ => new HistogramState(buckets));

        lock (state.Gate)
        {
            int bucketIndex = Array.BinarySearch(buckets, seconds);
            if (bucketIndex < 0)
            {
                bucketIndex = ~bucketIndex;
            }

            if (bucketIndex < buckets.Length)
            {
                state.BucketCounts[bucketIndex]++;
            }
            // 超出最大桶：只进 count/sum，不进任何 bucket（Prometheus 以 _count 为准）。

            state.Count++;
            state.SumTicks += (long)(seconds * 1_000_000_000d);
        }
    }

    private static string Key(string name, string labels)
    {
        return labels.Length == 0 ? name : $"{name}{{{labels}}}";
    }

    private static string MetricName(string key)
    {
        int open = key.IndexOf('{');
        return open < 0 ? key : key[..open];
    }

    private static string LabelPart(string key)
    {
        int open = key.IndexOf('{');
        return open < 0 ? string.Empty : key[(open + 1)..^1];
    }

    private static string StatusCodeClass(int statusCode)
    {
        return statusCode switch
        {
            >= 200 and < 300 => "2xx",
            >= 300 and < 400 => "3xx",
            >= 400 and < 500 => "4xx",
            >= 500 and < 600 => "5xx",
            _ => "other"
        };
    }

    private static string EscapeLabel(string value)
    {
        return value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace('\n', ' ');
    }

    /// <summary>
    /// 直方图累积状态。记录频率低（每请求/每采集一次），锁内只做数组累加；
    /// 求和用纳秒整数（原子读写），渲染时再换算秒，避免亚秒耗时的求和被截断。
    /// </summary>
    private sealed class HistogramState(double[] buckets)
    {
        public readonly object Gate = new();
        public readonly double[] Buckets = [.. buckets, double.PositiveInfinity];
        public readonly long[] BucketCounts = new long[buckets.Length + 1];
        public long Count;
        public long SumTicks;
    }
}
