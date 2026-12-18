using Bunit;
using DAP.Clients;
using DAP.Core.Shared.Contracts;
using DAP.Presentation.BlazorWeb.Client.Pages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using MudBlazor.Services;

namespace DAP.Tests.UnitTests;

/// <summary>
/// <see cref="ManagedDataDefinitions"/> 列表页测试：WASM 页面「加载成功 / 加载失败提示」
/// 交互样板的首个自动化覆盖——此前这层交互没有测试兜底，重构只能靠人工目检。
///
/// 数据访问通过 <see cref="IPlatformApiClient"/> 打桩，页面其余依赖（Snackbar、导航）
/// 由 bUnit 与 MudServices 提供真实实现。
/// </summary>
public class ManagedDataDefinitionsTests : TestContext
{
    private readonly Mock<IPlatformApiClient> _apiClient = new();

    public ManagedDataDefinitionsTests()
    {
        Services.AddMudServices();
        Services.AddLogging();
        Services.AddSingleton(_apiClient.Object);
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private static ManagedDataDefinitionDto CreateDefinition(
        string code = "POINT-001",
        string name = "一号点位",
        string acquisitionType = "Historian API",
        bool isEnabled = true)
    {
        return new ManagedDataDefinitionDto(
            Guid.NewGuid(),
            code,
            name,
            acquisitionType,
            "https://historian.local",
            code,
            "生产部",
            "CP1",
            "电量",
            "kWh",
            "示例节点",
            "{}",
            "{}",
            60,
            isEnabled,
            DateTimeOffset.UtcNow,
            null,
            "示例服务器");
    }

    [Fact]
    public void 加载成功后渲染节点行()
    {
        _apiClient
            .Setup(client => client.GetManagedDataDefinitionsAsync())
            .ReturnsAsync(new[]
            {
                CreateDefinition(code: "NODE-A", name: "一号节点"),
                CreateDefinition(code: "NODE-B", name: "二号节点", isEnabled: false)
            });

        IRenderedComponent<ManagedDataDefinitions> cut = RenderComponent<ManagedDataDefinitions>();

        cut.WaitForAssertion(() => Assert.Contains("NODE-A", cut.Markup), TimeSpan.FromSeconds(5));
        Assert.Contains("一号节点", cut.Markup);
        Assert.Contains("NODE-B", cut.Markup);
        // 加载失败提示不应出现。
        Assert.DoesNotContain("数据加载失败", cut.Markup);
    }

    [Fact]
    public void 加载失败时展示中文错误提示()
    {
        _apiClient
            .Setup(client => client.GetManagedDataDefinitionsAsync())
            .ThrowsAsync(new HttpRequestException("No such host is known. (historian:443)"));

        IRenderedComponent<ManagedDataDefinitions> cut = RenderComponent<ManagedDataDefinitions>();

        // 中文兜底文案（UserFacingErrors.Describe 把英文框架异常翻译成中文结论）。
        cut.WaitForAssertion(
            () => Assert.Contains("数据加载失败", cut.Markup), TimeSpan.FromSeconds(5));
        // 英文框架消息绝不能透传到界面。
        Assert.DoesNotContain("No such host", cut.Markup);
    }

    [Fact]
    public void 空清单时展示空状态而非错误()
    {
        _apiClient
            .Setup(client => client.GetManagedDataDefinitionsAsync())
            .ReturnsAsync(Array.Empty<ManagedDataDefinitionDto>());

        IRenderedComponent<ManagedDataDefinitions> cut = RenderComponent<ManagedDataDefinitions>();

        // 空状态文案是确定的正向信号：OnInitializedAsync 完成且无错误时的落点。
        cut.WaitForAssertion(
            () => Assert.Contains("当前还没有符合条件的后台数据定义", cut.Markup), TimeSpan.FromSeconds(5));
        Assert.DoesNotContain("数据加载失败", cut.Markup);
    }

    [Fact]
    public void 搜索过滤只显示匹配的节点()
    {
        _apiClient
            .Setup(client => client.GetManagedDataDefinitionsAsync())
            .ReturnsAsync(new[]
            {
                CreateDefinition(code: "NODE-HIST", acquisitionType: "Historian API"),
                CreateDefinition(code: "NODE-MOD", acquisitionType: "Modbus TCP")
            });

        IRenderedComponent<ManagedDataDefinitions> cut = RenderComponent<ManagedDataDefinitions>();

        // 初始「全部」：两个节点都渲染。
        cut.WaitForAssertion(() => Assert.Contains("NODE-HIST", cut.Markup), TimeSpan.FromSeconds(5));
        Assert.Contains("NODE-MOD", cut.Markup);

        // 搜索框输入过滤词（客户端内存过滤，不发请求）。
        cut.Find("input").Input("NODE-HIST");
        cut.Render();

        Assert.Contains("NODE-HIST", cut.Markup);
        Assert.DoesNotContain("NODE-MOD", cut.Markup);
    }
}
