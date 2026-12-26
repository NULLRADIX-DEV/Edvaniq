using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;

using Microsoft.IdentityModel.JsonWebTokens;

namespace Edvaniq.Services.Content.IntegrationTests;

// Flashcards' answer to the worker, behind the real client and only for Content's own token
public sealed class FlashcardsStub : HttpMessageHandler
{
    private readonly ConcurrentDictionary<Guid, IReadOnlyList<string>> fronts = new();
    private readonly ConcurrentDictionary<Guid, bool> down = new();

    public ConcurrentQueue<Guid> Asked { get; } = new();

    public void Give(Guid topicId, params string[] topicFronts) => fronts[topicId] = topicFronts;

    public void Down(Guid topicId) => down[topicId] = true;

    public void Up(Guid topicId) => down.TryRemove(topicId, out _);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(Answer(request));

    private HttpResponseMessage Answer(HttpRequestMessage request)
    {
        if (request.Headers.Authorization is not { Scheme: "Bearer", Parameter: { } token }
            || !new JsonWebToken(token).TryGetPayloadValue<string>("client_id", out var caller) || caller != "content")
        {
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }

        if (request.Method != HttpMethod.Get
            || request.RequestUri!.AbsolutePath.Split('/') is not ["", "internal", "topics", var id, "card-fronts"]
            || !Guid.TryParse(id, out var topic))
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        Asked.Enqueue(topic);
        return down.ContainsKey(topic)
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { fronts = fronts.GetValueOrDefault(topic) ?? [] }) };
    }
}