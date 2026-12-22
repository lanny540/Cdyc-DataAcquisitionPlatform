using System.Net;
using System.Net.Http.Json;
using DAP.Clients;
using DAP.Core.Shared.Contracts;

namespace DAP.Tests.UnitTests;

public sealed class CollectionDataClientTests
{
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "请重新登录")]
    [InlineData(HttpStatusCode.Forbidden, "请联系管理员核对授权")]
    public async Task CollectionQueriesDistinguishAccessDenialFromEmptyData(HttpStatusCode status, string hint)
    {
        using HttpClient http = CreateHttpClient(status);
        PlatformApiClient client = new(http);

        CollectionDataAccessException recent =
            await Assert.ThrowsAsync<CollectionDataAccessException>(() => client.GetCollectionDataAsync());
        CollectionDataAccessException history =
            await Assert.ThrowsAsync<CollectionDataAccessException>(() =>
                client.GetCollectionHistoryAsync(CreateHistoryQuery()));

        Assert.Contains(hint, recent.Message);
        Assert.Equal(recent.Message, history.Message);
    }

    [Fact]
    public async Task SuccessfulQueriesCanReturnNoRecords()
    {
        using HttpClient http = CreateHttpClient(HttpStatusCode.OK);
        PlatformApiClient client = new(http);

        Assert.Empty(await client.GetCollectionDataAsync());
        CollectionHistoryPage history = await client.GetCollectionHistoryAsync(CreateHistoryQuery());
        Assert.Empty(history.Records);
        Assert.Equal(0, history.TotalCount);
    }

    [Fact]
    public async Task ServiceFailureIsNotAnAccessDenial()
    {
        using HttpClient http = CreateHttpClient(HttpStatusCode.ServiceUnavailable);
        PlatformApiClient client = new(http);

        HttpRequestException error =
            await Assert.ThrowsAsync<HttpRequestException>(() => client.GetCollectionDataAsync());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, error.StatusCode);
    }

    private static CollectionHistoryQuery CreateHistoryQuery()
    {
        return new CollectionHistoryQuery(Guid.NewGuid(), DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch.AddDays(1));
    }

    private static HttpClient CreateHttpClient(HttpStatusCode status)
    {
        return new HttpClient(new StatusHandler(status)) { BaseAddress = new Uri("https://example.test") };
    }

    private sealed class StatusHandler(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            HttpResponseMessage response = new(status);
            if (status == HttpStatusCode.OK)
            {
                response.Content =
                    request.RequestUri?.AbsolutePath.EndsWith("/history", StringComparison.Ordinal) == true
                        ? JsonContent.Create(new CollectionHistoryPage([], 0))
                        : JsonContent.Create(Array.Empty<CollectionDataRecordDto>());
            }

            return Task.FromResult(response);
        }
    }
}
