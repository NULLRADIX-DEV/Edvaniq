using System.Net;
using System.Text;

using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// #255: the name for the shell, asked once per account and kept only after a success.
public sealed class HttpAccountProfileTests
{
    [Fact]
    public async Task Name_IsAskedOnce_PerAccount()
    {
        var requests = new List<HttpRequestMessage>();
        var profile = Profile(requests, Ok("Lernfuchs"), Ok("Otto"));

        var first = await profile.NameAsync("key-1", TestContext.Current.CancellationToken);
        var again = await profile.NameAsync("key-1", TestContext.Current.CancellationToken);
        var other = await profile.NameAsync("key-2", TestContext.Current.CancellationToken);

        Assert.Equal(("Lernfuchs", "Lernfuchs", "Otto"), (first, again, other));
        Assert.Equal(2, requests.Count);
        Assert.All(requests, request => Assert.Equal(new Uri("https://edvaniq.test/api/identity/accounts/me"), request.RequestUri));
        Assert.All(requests, request => Assert.Equal(HttpMethod.Get, request.Method));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Failure_IsNoName_AndIsNotKept(HttpStatusCode status)
    {
        var requests = new List<HttpRequestMessage>();
        var profile = Profile(requests, new HttpResponseMessage(status), Ok("Lernfuchs"));

        var failed = await profile.NameAsync("key-1", TestContext.Current.CancellationToken);
        var later = await profile.NameAsync("key-1", TestContext.Current.CancellationToken);

        Assert.Null(failed);
        Assert.Equal("Lernfuchs", later);
        Assert.Equal(2, requests.Count);
    }

    [Theory]
    [InlineData("<html>Bad Gateway</html>", "text/html")]
    [InlineData("{\"name\":", "application/json")]
    [InlineData("{\"name\":\"  \"}", "application/json")]
    public async Task UnreadableAnswer_IsNoName(string body, string mediaType)
    {
        var profile = Profile([], new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, mediaType) });

        Assert.Null(await profile.NameAsync("key-1", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task NoConnection_IsNoName()
    {
        var profile = new HttpAccountProfile(new HttpClient(new Handler((_, _) => throw new HttpRequestException("down")))
        {
            BaseAddress = new Uri("https://edvaniq.test/"),
        });

        Assert.Null(await profile.NameAsync("key-1", TestContext.Current.CancellationToken));
    }

    private static HttpAccountProfile Profile(List<HttpRequestMessage> requests, params HttpResponseMessage[] answers)
    {
        var queue = new Queue<HttpResponseMessage>(answers);
        return new HttpAccountProfile(new HttpClient(new Handler((request, _) =>
        {
            requests.Add(request);
            return Task.FromResult(queue.Dequeue());
        })) { BaseAddress = new Uri("https://edvaniq.test/") });
    }

    private static HttpResponseMessage Ok(string name) =>
        new(HttpStatusCode.OK) { Content = new StringContent($$"""{"name":"{{name}}"}""", Encoding.UTF8, "application/json") };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            answer(request, cancellationToken);
    }
}