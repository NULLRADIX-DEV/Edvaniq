using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// GET /learning-goals/{id}/profile in place of Planning, only the owner's token finds a goal.
public sealed class PlanningStub : HttpMessageHandler
{
    private readonly ConcurrentDictionary<Guid, (string Owner, DateOnly? ExamDate)> goals = new();
    private readonly ConcurrentDictionary<string, HttpStatusCode> down = new();
    private readonly ConcurrentDictionary<string, bool> hanging = new();

    public ConcurrentQueue<(HttpMethod Method, string Path, string? User)> Requests { get; } = new();

    public void Set(string owner, Guid goal, DateOnly? examDate) => goals[goal] = (owner, examDate);

    public void Down(string user, HttpStatusCode status) => down[user] = status;

    public void Hang(string user) => hanging[user] = true;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var user = KnowledgeStub.UserOf(request.Headers.Authorization?.ToString());
        Requests.Enqueue((request.Method, request.RequestUri!.AbsolutePath, user));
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

        if (request.RequestUri.AbsolutePath.Split('/') is not ["", "learning-goals", var text, "profile"]
            || !Guid.TryParse(text, out var id)
            || !goals.TryGetValue(id, out var goal)
            || goal.Owner != user)
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new { id, level = (string?)null, outputLanguage = "de", examDate = goal.ExamDate }),
        };
    }
}