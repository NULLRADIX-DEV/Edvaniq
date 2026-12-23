using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Edvaniq.Services.Planning.IntegrationTests;

// answers only with what was set for the token of the request and keeps every request
public sealed class AssessmentStub(OutgoingCalls calls)
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<Guid, string>> pools = new();
    private readonly ConcurrentDictionary<string, HttpStatusCode?> failures = new();
    private readonly ConcurrentDictionary<(string Token, Guid BlockId), StubAnswer[]> answers = new();
    private readonly ConcurrentDictionary<(string Token, Guid Goal), StubMistake[]> mistakes = new();

    public ConcurrentQueue<(string? Token, string PathAndQuery)> Requests { get; } = new();

    public void Set(string token, Guid topicId, string status = "ready") =>
        pools.GetOrAdd(token, _ => new())[topicId] = status;

    // GET /answers?blockId= gives these for the block, whatever sessions are named.
    public void SetAnswers(string token, Guid blockId, params StubAnswer[] given) => answers[(token, blockId)] = given;

    // GET /answers/mistakes gives these for the goal, in this order.
    public void SetMistakes(string token, Guid goal, params StubMistake[] wrong) => mistakes[(token, goal)] = wrong;

    // Requests with this token can't connect at all.
    public void Unreachable(string token) => failures[token] = null;

    public void Fail(string token, HttpStatusCode status) => failures[token] = status;

    public IReadOnlyList<(string? Token, string PathAndQuery)> RequestsWith(string token) =>
        [.. Requests.Where(request => request.Token == token)];

    public HttpMessageHandler Handler() => new StubHandler(this, calls);

    public sealed record StubAnswer(Guid AnswerId, Guid TopicId, bool Correct, DateTime AnsweredAt);

    public sealed record StubMistake(Guid QuestionId, Guid TopicId, bool SavedAsCard = false);

    private sealed class StubHandler(AssessmentStub assessment, OutgoingCalls calls) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var token = request.Headers.Authorization is { Scheme: "Bearer", Parameter: { } parameter } ? parameter : null;
            assessment.Requests.Enqueue((token, request.RequestUri!.PathAndQuery));
            using var open = await calls.EnterAsync(token, request.RequestUri.AbsolutePath, cancellationToken);

            if (token is not null && assessment.failures.TryGetValue(token, out var failure))
            {
                return failure is { } status
                    ? new HttpResponseMessage(status) { Content = new StringContent("boom", Encoding.UTF8, "text/plain") }
                    : throw new HttpRequestException("Connection refused (assessment-api:8080)");
            }

            if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath == "/answers" && token is not null)
            {
                var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
                var block = Guid.Parse(query["blockId"]!);
                var answers = assessment.answers.TryGetValue((token, block), out var given) ? given : [];
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { answers }, options: JsonSerializerOptions.Web),
                };
            }

            if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath == "/answers/mistakes" && token is not null)
            {
                var goal = Guid.Parse(System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query)["learningGoalId"]!);
                var wrong = assessment.mistakes.TryGetValue((token, goal), out var stored) ? stored : [];
                var questions = wrong.Select(entry => new
                {
                    questionId = entry.QuestionId,
                    topicId = entry.TopicId,
                    answerId = Guid.NewGuid(),
                    answeredAt = DateTime.UtcNow,
                    savedAsCard = entry.SavedAsCard,
                });
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { questions }, options: JsonSerializerOptions.Web),
                };
            }

            if (request.Method != HttpMethod.Get || request.RequestUri.AbsolutePath != "/question-pools" || token is null)
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            // Shaped like Assessment's answer, the count only for show: Planning reads the status.
            var topics = assessment.pools.TryGetValue(token, out var known)
                ? known.Select(topic => new { topicId = topic.Key, questions = topic.Value == "ready" ? 15 : 0, status = topic.Value }).ToArray()
                : [];
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { minQuestions = 2, topics }, options: JsonSerializerOptions.Web),
            };
        }
    }
}