using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// POST /attempts/{id}/card in place of Assessment, only the owner's token finds an answer.
public sealed class AssessmentStub : HttpMessageHandler
{
    private readonly ConcurrentDictionary<Guid, Answered> answers = new();
    private readonly ConcurrentDictionary<string, HttpStatusCode> down = new();
    private readonly ConcurrentDictionary<string, bool> hanging = new();
    private readonly ConcurrentDictionary<Guid, Func<Task>> meanwhile = new();

    public ConcurrentQueue<KnowledgeStub.Received> Requests { get; } = new();

    // Refusal is the code of a 409.
    public Answered AddAnswer(
        string owner, string text = "Was spaltet Licht?", string[]? rights = null, Guid? question = null, Guid? document = null, string? refusal = null)
    {
        var answer = new Answered(
            Guid.NewGuid(), owner, question ?? Guid.NewGuid(), Guid.NewGuid(), document ?? Guid.NewGuid(), Guid.NewGuid(), text, rights ?? ["Wasser"], refusal);
        answers[answer.Id] = answer;
        return answer;
    }

    public void Down(string user, HttpStatusCode status) => down[user] = status;

    public void Hang(string user) => hanging[user] = true;

    // Runs after Assessment looked at the answer and before its response arrives.
    public void Meanwhile(Guid answer, Func<Task> action) => meanwhile[answer] = action;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var user = KnowledgeStub.UserOf(request.Headers.Authorization?.ToString());
        Requests.Enqueue(new(request.Method, request.RequestUri!.AbsolutePath, user, [.. request.Headers.Select(header => header.Key)]));
        if (user is null)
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

        if (request.Method != HttpMethod.Post
            || request.RequestUri.AbsolutePath.Split('/') is not ["", "attempts", var text, "card"]
            || !Guid.TryParse(text, out var id)
            || !answers.TryGetValue(id, out var answer)
            || answer.Owner != user)
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        if (answer.Refusal is { } code)
        {
            return new HttpResponseMessage(HttpStatusCode.Conflict) { Content = JsonContent.Create(new { status = 409, code }) };
        }

        if (meanwhile.TryRemove(id, out var action))
        {
            await action();
        }

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new
            {
                questionId = answer.Question,
                topicId = answer.Topic,
                text = answer.Text,
                answers = answer.Rights,
                explanation = "Die Lichtreaktion spaltet Wasser.",
                source = new { documentId = answer.Document, sectionId = answer.Section, model = "simulated", promptVersion = "questions-9" },
            }),
        };
    }

    public sealed record Answered(
        Guid Id, string Owner, Guid Question, Guid Topic, Guid Document, Guid Section, string Text, string[] Rights, string? Refusal);
}