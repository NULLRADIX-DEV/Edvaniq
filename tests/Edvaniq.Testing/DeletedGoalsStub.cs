using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;

using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Edvaniq.Testing;

// Planning's deleted learning goals and their confirmations, only for the token of the client
public sealed class DeletedGoalsStub(string client) : HttpMessageHandler
{
    private readonly ConcurrentQueue<(DateTime DeletedAt, Dictionary<string, object> Body)> goals = new();

    // The since of every request
    public ConcurrentQueue<DateTime> Asked { get; } = new();

    // Every goal the client confirmed, repeats too
    public ConcurrentQueue<Guid> Confirmed { get; } = new();

    // Runs before a confirmation is answered
    public Action<Guid>? Confirming { get; set; }

    public HttpStatusCode ConfirmStatus { get; set; } = HttpStatusCode.NoContent;

    // Anything but OK comes without a body
    public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

    // Without a choice the field is missing, and confirmed too
    public void Delete(string userId, Guid id, DateTime deletedAt, bool? deleteOwnCards = null, bool? confirmed = null)
    {
        var body = new Dictionary<string, object> { ["id"] = id, ["userId"] = userId, ["deletedAt"] = deletedAt };
        if (confirmed is { } done)
        {
            body["confirmed"] = done;
        }

        if (deleteOwnCards is { } choice)
        {
            body["deleteOwnCards"] = choice;
        }

        goals.Enqueue((deletedAt, body));
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(Answer(request));

    private HttpResponseMessage Answer(HttpRequestMessage request)
    {
        if (request.Headers.Authorization is not { Scheme: "Bearer", Parameter: { } token }
            || !new JsonWebToken(token).TryGetPayloadValue<string>("client_id", out var caller) || caller != client)
        {
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }

        const string List = "/internal/deleted-learning-goals";
        var path = request.RequestUri!.AbsolutePath;
        if (request.Method == HttpMethod.Put && path.StartsWith($"{List}/", StringComparison.Ordinal) && path.EndsWith("/confirmation", StringComparison.Ordinal))
        {
            var id = Guid.Parse(path.Split('/')[^2]);
            Confirming?.Invoke(id);
            Confirmed.Enqueue(id);
            return new HttpResponseMessage(ConfirmStatus);
        }

        if (request.Method != HttpMethod.Get || path != List)
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        var since = DateTime.Parse(
            QueryHelpers.ParseQuery(request.RequestUri.Query)["since"].ToString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        Asked.Enqueue(since);
        return Status == HttpStatusCode.OK
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(goals.Where(goal => goal.DeletedAt >= since || goal.Body.GetValueOrDefault("confirmed") is false).Select(goal => goal.Body)) }
            : new HttpResponseMessage(Status);
    }
}