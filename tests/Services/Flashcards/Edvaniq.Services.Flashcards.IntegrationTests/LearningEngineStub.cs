using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// GET /mastery in place of LearningEngine, for the user of the token.
public sealed class LearningEngineStub : HttpMessageHandler
{
    private readonly ConcurrentDictionary<string, (Guid Topic, int Mastery)[]> topics = new();
    private readonly ConcurrentDictionary<string, HttpStatusCode> down = new();
    private readonly ConcurrentDictionary<string, bool> hanging = new();

    public void Set(string user, params (Guid Topic, int Mastery)[] mastery) => topics[user] = mastery;

    public void Down(string user, HttpStatusCode status) => down[user] = status;

    public void Hang(string user) => hanging[user] = true;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (KnowledgeStub.UserOf(request.Headers.Authorization?.ToString()) is not { } user)
        {
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }

        if (hanging.ContainsKey(user))
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        if (down.TryGetValue(user, out var status))
        {
            return new HttpResponseMessage(status);
        }

        if (request.RequestUri!.PathAndQuery != "/mastery")
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        var entries = topics.GetValueOrDefault(user, []).Select(entry => new { topicId = entry.Topic, mastery = entry.Mastery, state = "building" });
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { ruleVersion = 1, topics = entries }) };
    }
}