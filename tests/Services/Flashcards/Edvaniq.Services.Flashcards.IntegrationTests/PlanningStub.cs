using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// The three queries to Planning, only the owner's token finds a goal.
public sealed class PlanningStub : HttpMessageHandler
{
    private readonly ConcurrentDictionary<Guid, (string Owner, DateOnly? ExamDate)> goals = new();
    private readonly ConcurrentDictionary<string, Func<DayOfWeek, int>> budgets = new();
    private readonly ConcurrentDictionary<string, Guid[]> completed = new();
    private readonly ConcurrentDictionary<string, HttpStatusCode> down = new();
    private readonly ConcurrentDictionary<string, bool> hanging = new();

    public ConcurrentQueue<(HttpMethod Method, string Path, string? User)> Requests { get; } = new();

    public void Set(string owner, Guid goal, DateOnly? examDate) => goals[goal] = (owner, examDate);

    public void SetBudget(string user, Func<DayOfWeek, int> minutes) => budgets[user] = minutes;

    public void SetCompleted(string user, params Guid[] goals) => completed[user] = goals;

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

        if (request.RequestUri.AbsolutePath == "/daily-budget")
        {
            var minutes = budgets.GetValueOrDefault(user) ?? (_ => 30);
            var body = Enum.GetValues<DayOfWeek>().ToDictionary(day => JsonNamingPolicy.CamelCase.ConvertName($"{day}"), day => (object)minutes(day));
            body["isDefault"] = !budgets.ContainsKey(user);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
        }

        if (request.RequestUri.AbsolutePath == "/learning-goals/completed")
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(completed.GetValueOrDefault(user) ?? []) };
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