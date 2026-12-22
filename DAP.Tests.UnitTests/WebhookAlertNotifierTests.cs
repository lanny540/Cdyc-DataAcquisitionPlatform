using DAP.Presentation.BlazorWeb.Services.Alerting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DAP.Tests.UnitTests;

public sealed class WebhookAlertNotifierTests
{
    [Fact]
    public async Task SendAsync_TimeoutReturnsFailureForRetry()
    {
        using HttpClient client = new(new CancelHandler());
        WebhookAlertNotifier notifier = CreateNotifier(client);

        Assert.False(await notifier.SendAsync("告警", "内容", false));
    }

    [Fact]
    public async Task SendAsync_RequestedCancellationPropagates()
    {
        using HttpClient client = new(new CancelHandler());
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        WebhookAlertNotifier notifier = CreateNotifier(client);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            notifier.SendAsync("告警", "内容", false, cancellation.Token));
    }

    private static WebhookAlertNotifier CreateNotifier(HttpClient client) =>
        new(new ClientFactory(client), Options.Create(new PlatformAlertOptions
        {
            WebhookUrl = "https://example.test"
        }), NullLogger<WebhookAlertNotifier>.Instance);

    private sealed class ClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class CancelHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) => throw new OperationCanceledException(cancellationToken);
    }
}
