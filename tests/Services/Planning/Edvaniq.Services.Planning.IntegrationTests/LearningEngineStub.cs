using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Edvaniq.Services.Planning.IntegrationTests;

// answers only with what was set for the token of the request and keeps every request
public sealed class LearningEngineStub(OutgoingCalls calls)
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<Guid, (int Mastery, string State)>> masteries = new();
    private readonly ConcurrentDictionary<string, Failure> failures = new();
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<Guid, StubChange>> changes = new();
    private readonly ConcurrentDictionary<string, int> missing = new();
    private readonly ConcurrentDictionary<string, int> cardReviews = new();
    private readonly ConcurrentDictionary<(string Token, Guid Goal), Guid[]> decayed = new();

    public ConcurrentQueue<(string? Token, string PathAndQuery)> Requests { get; } = new();

    public void Set(string token, Guid topicId, int mastery, string state = "building") =>
        masteries.GetOrAdd(token, _ => new())[topicId] = (mastery, state);

    // GET /mastery/changes names the topic with these standings, when it is asked for.
    public void SetChange(string token, Guid topicId, StubStanding? before, StubStanding? after, bool introduced = false) =>
        changes.GetOrAdd(token, _ => new())[topicId] = new StubChange(topicId, before, after, introduced);

    // GET /mastery/decayed names these topics for the goal.
    public void SetDecayed(string token, Guid goal, params Guid[] topics) => decayed[(token, goal)] = topics;

    // GET /mastery/changes says this many of the answers haven't arrived.
    public void SetMissing(string token, int count) => missing[token] = count;

    // GET /mastery/changes has this many card reviews, the rest of cardReviews is missing.
    public void SetCardReviews(string token, int count) => cardReviews[token] = count;

    // Requests with this token can't connect at all.
    public void Unreachable(string token) => failures[token] = new Failure(null, "");

    // Requests with this token are answered again.
    public void Reachable(string token) => failures.TryRemove(token, out _);

    // Requests with this token get this status and body.
    public void Fail(string token, HttpStatusCode status, string body) => failures[token] = new Failure(status, body);

    public IReadOnlyList<(string? Token, string PathAndQuery)> RequestsWith(string token) =>
        [.. Requests.Where(request => request.Token == token)];

    public HttpMessageHandler Handler() => new StubHandler(this, calls);

    public sealed record StubStanding(int Mastery, string State);

    private sealed record StubChange(Guid TopicId, StubStanding? Before, StubStanding? After, bool Introduced);

    private sealed record Failure(HttpStatusCode? Status, string Body);

    private sealed class StubHandler(LearningEngineStub learningEngine, OutgoingCalls calls) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var token = request.Headers.Authorization is { Scheme: "Bearer", Parameter: { } parameter } ? parameter : null;
            learningEngine.Requests.Enqueue((token, request.RequestUri!.PathAndQuery));
            using var open = await calls.EnterAsync(token, request.RequestUri.AbsolutePath, cancellationToken);

            if (token is not null && learningEngine.failures.TryGetValue(token, out var failure))
            {
                if (failure.Status is not { } status)
                {
                    throw new HttpRequestException("Connection refused (learningengine-api:8080)");
                }

                return new HttpResponseMessage(status)
                {
                    Content = new StringContent(failure.Body, Encoding.UTF8, "text/plain"),
                };
            }

            if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath == "/mastery/changes" && token is not null)
            {
                var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
                var asked = query.GetValues("topicId") ?? [];
                var expected = int.Parse(query["cardReviews"] ?? "0", System.Globalization.CultureInfo.InvariantCulture);
                var stored = learningEngine.changes.TryGetValue(token, out var set) ? set : new();
                var topicChanges = asked.Select(Guid.Parse).Where(stored.ContainsKey).Select(id => stored[id]).ToArray();
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(
                        new
                        {
                            ruleVersion = 4,
                            missingAnswers = learningEngine.missing.GetValueOrDefault(token),
                            missingCardReviews = Math.Max(0, expected - learningEngine.cardReviews.GetValueOrDefault(token)),
                            topics = topicChanges,
                        },
                        options: JsonSerializerOptions.Web),
                };
            }

            if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath == "/mastery/decayed" && token is not null)
            {
                var goal = Guid.Parse(System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query)["learningGoalId"]!);
                var faded = learningEngine.decayed.TryGetValue((token, goal), out var named) ? named : [];
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(
                        new
                        {
                            ruleVersion = 4,
                            threshold = 80,
                            topics = faded.Select(id => new { topicId = id, mastery = 70, masteryAtLastAnswer = 85, lastAnsweredAt = DateTime.UtcNow }),
                        },
                        options: JsonSerializerOptions.Web),
                };
            }

            if (request.Method != HttpMethod.Get || request.RequestUri.AbsolutePath != "/mastery" || token is null)
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            // Shaped like LearningEngine's answer.
            var topics = learningEngine.masteries.TryGetValue(token, out var known)
                ? known.Select(topic => new { topicId = topic.Key, mastery = topic.Value.Mastery, state = topic.Value.State }).ToArray()
                : [];
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { ruleVersion = 4, topics }, options: JsonSerializerOptions.Web),
            };
        }
    }
}