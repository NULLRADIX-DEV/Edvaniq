using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Edvaniq.Services.Planning.IntegrationTests;

// knows GET /cards/due and /cards/learned, anything else is a 404 and shows up in Requests
public sealed class FlashcardsStub(OutgoingCalls calls)
{
    public const string DuePath = "/cards/due";

    public const string LearnedPath = "/cards/learned";

    private readonly ConcurrentDictionary<string, ConcurrentDictionary<Guid, (int Due, int New)>> cards = new();
    private readonly ConcurrentDictionary<string, int> newCardsLeft = new();
    private readonly ConcurrentDictionary<string, (int Cards, int Reviews, DateTime? Last)> learned = new();

    public ConcurrentQueue<(string? Token, string PathAndQuery)> Requests { get; } = new();

    // due counts the new ones too
    public void Set(string token, Guid topicId, int due, int unseen = 0) =>
        cards.GetOrAdd(token, _ => new())[topicId] = (due, unseen);

    public void SetNewCardsLeft(string token, int count) => newCardsLeft[token] = count;

    public void SetLearned(string token, int cards, int reviews, DateTime? last = null) => learned[token] = (cards, reviews, last);

    public IReadOnlyList<string> RequestsWith(string token) =>
        [.. Requests.Where(request => request.Token == token).Select(request => request.PathAndQuery)];

    public HttpMessageHandler Handler() => new StubHandler(this, calls);

    private sealed class StubHandler(FlashcardsStub flashcards, OutgoingCalls calls) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var token = request.Headers.Authorization is { Scheme: "Bearer", Parameter: { } parameter } ? parameter : null;
            flashcards.Requests.Enqueue((token, request.RequestUri!.PathAndQuery));
            using var open = await calls.EnterAsync(token, request.RequestUri.AbsolutePath, cancellationToken);
            if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath == LearnedPath && token is not null)
            {
                var (cards, reviews, lastReviewedAt) = flashcards.learned.GetValueOrDefault(token);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { cards, reviews, lastReviewedAt }, options: JsonSerializerOptions.Web),
                };
            }

            if (request.Method != HttpMethod.Get || request.RequestUri.PathAndQuery != DuePath || token is null)
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            var topics = (flashcards.cards.TryGetValue(token, out var known) ? known : new())
                .Select(topic => new { learningGoalId = Guid.NewGuid(), topicId = topic.Key, dueCards = topic.Value.Due, newCards = topic.Value.New })
                .ToArray();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(
                    new { topics, newCardsLeft = flashcards.newCardsLeft.TryGetValue(token, out var left) ? left : 20 }, options: JsonSerializerOptions.Web),
            };
        }
    }
}