using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// GET /topics/{id} in place of Knowledge, only the owner's token finds a topic.
public sealed class KnowledgeStub : HttpMessageHandler
{
    private readonly ConcurrentDictionary<Guid, (string Owner, Guid Goal, bool Hidden)> topics = new();
    private readonly ConcurrentDictionary<string, HttpStatusCode> down = new();
    private readonly ConcurrentDictionary<string, bool> hanging = new();
    private readonly ConcurrentDictionary<Guid, Func<Task>> meanwhile = new();

    public ConcurrentQueue<Received> Requests { get; } = new();

    public Guid AddTopic(string owner, Guid? goal = null, bool hidden = false)
    {
        var topic = Guid.NewGuid();
        topics[topic] = (owner, goal ?? Guid.NewGuid(), hidden);
        return topic;
    }

    public void Down(string user, HttpStatusCode status) => down[user] = status;

    public void Hang(string user) => hanging[user] = true;

    // Runs after Knowledge looked at the topic and before its answer arrives.
    public void Meanwhile(Guid topic, Func<Task> action) => meanwhile[topic] = action;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var user = UserOf(request.Headers.Authorization?.ToString());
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

        if (request.Method != HttpMethod.Get
            || request.RequestUri.AbsolutePath.Split('/') is not ["", "topics", var text]
            || !Guid.TryParse(text, out var id)
            || !topics.TryGetValue(id, out var topic)
            || topic.Owner != user)
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        if (meanwhile.TryRemove(id, out var action))
        {
            await action();
        }

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new { id, learningGoalId = topic.Goal, name = "Optik", hidden = topic.Hidden }),
        };
    }

    // Unchecked, the service checked the token before it asked.
    internal static string? UserOf(string? authorization)
    {
        if (authorization?.Split(' ') is not ["Bearer", var token] || token.Split('.') is not [_, var payload, _])
        {
            return null;
        }

        var base64 = payload.Replace('-', '+').Replace('_', '/');
        base64 = base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '=');
        using var json = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(base64)));
        return json.RootElement.TryGetProperty("sub", out var sub) ? sub.GetString() : null;
    }

    public sealed record Received(HttpMethod Method, string Path, string? User, IReadOnlyList<string> Headers);
}