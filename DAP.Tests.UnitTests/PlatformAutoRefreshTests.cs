using Bunit;
using DAP.Presentation.BlazorWeb.Client.Common;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;

namespace DAP.Tests.UnitTests;

/// <summary>
/// <see cref="PlatformAutoRefresh"/> 组件测试：WASM 端 bUnit 测试基建的样板。
///
/// 覆盖组件的「参数驱动渲染」契约；定时循环（Task.Delay 驱动）不做真实时钟断言，
/// 避免测试随机器负载抖动——时间维度的行为由代码审查与页面实测保障。
/// </summary>
public class PlatformAutoRefreshTests : TestContext
{
    public PlatformAutoRefreshTests()
    {
        // MudBlazor 组件渲染所需的基础服务（resize observer 等 JS 依赖由 bUnit 的 JS 桩承接）。
        Services.AddMudServices();
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [Fact]
    public void 默认暂停时显示暂停文案与占位时间()
    {
        IRenderedComponent<PlatformAutoRefresh> cut = RenderComponent<PlatformAutoRefresh>();

        Assert.Contains("自动刷新已暂停", cut.Markup);
        Assert.Contains("--:--:--", cut.Markup);
    }

    [Theory]
    [InlineData(30, "30 秒后刷新")]
    [InlineData(60, "60 秒后刷新")]
    [InlineData(180, "180 秒后刷新")]
    public void 启用后按传入间隔显示倒计时初始值(int intervalSeconds, string expected)
    {
        IRenderedComponent<PlatformAutoRefresh> cut = RenderComponent<PlatformAutoRefresh>(parameters => parameters
            .Add(component => component.Enabled, true)
            .Add(component => component.IntervalSeconds, intervalSeconds));

        Assert.Contains(expected, cut.Markup);
    }

    [Fact]
    public void 传入最近更新时间后渲染本地时刻文本()
    {
        DateTimeOffset lastUpdated = new(2026, 12, 18, 6, 30, 15, TimeSpan.Zero);

        IRenderedComponent<PlatformAutoRefresh> cut = RenderComponent<PlatformAutoRefresh>(parameters => parameters
            .Add(component => component.LastUpdatedAt, lastUpdated));

        // 渲染走 ToLocalTime，具体时区随运行环境；断言「不再显示占位符」即可，
        // 时刻精确值属于环境相关行为，不写死。
        Assert.DoesNotContain("--:--:--", cut.Markup);
    }

    [Fact]
    public void 忙碌标志显示忙碌指示器()
    {
        IRenderedComponent<PlatformAutoRefresh> cut = RenderComponent<PlatformAutoRefresh>(parameters => parameters
            .Add(component => component.Enabled, true)
            .Add(component => component.IntervalSeconds, 60)
            .Add(component => component.IsBusy, true));

        // IsBusy 的契约是显示忙碌指示器（MudProgressCircular），倒计时文案不受影响。
        Assert.Contains("mud-progress-circular", cut.Markup);
    }

    [Fact]
    public void 空闲时不显示忙碌指示器()
    {
        IRenderedComponent<PlatformAutoRefresh> cut = RenderComponent<PlatformAutoRefresh>(parameters => parameters
            .Add(component => component.Enabled, true)
            .Add(component => component.IntervalSeconds, 60)
            .Add(component => component.IsBusy, false));

        Assert.DoesNotContain("mud-progress-circular", cut.Markup);
    }

    [Fact]
    public async Task 开关切换回传启用状态()
    {
        bool? reported = null;
        IRenderedComponent<PlatformAutoRefresh> cut = RenderComponent<PlatformAutoRefresh>(parameters => parameters
            .Bind(component => component.Enabled, false, value => reported = value));

        // 触发组件内开关的值变更：组件把新值经 EnabledChanged 回传给宿主。
        await cut.InvokeAsync(async () =>
            await cut.FindComponent<MudSwitch<bool>>().Instance.ValueChanged.InvokeAsync(true));

        Assert.True(reported);
        Assert.Contains("秒后刷新", cut.Markup);
    }

    [Fact]
    public async Task 换挡回调回传新间隔并重置倒计时()
    {
        int? reported = null;
        IRenderedComponent<PlatformAutoRefresh> cut = RenderComponent<PlatformAutoRefresh>(parameters => parameters
            .Add(component => component.Enabled, true)
            .Bind(component => component.IntervalSeconds, 30, value => reported = value));

        await cut.InvokeAsync(async () =>
            await cut.FindComponent<MudSelect<int>>().Instance.ValueChanged.InvokeAsync(300));

        Assert.Equal(300, reported);
        Assert.Contains("300 秒后刷新", cut.Markup);
    }
}
