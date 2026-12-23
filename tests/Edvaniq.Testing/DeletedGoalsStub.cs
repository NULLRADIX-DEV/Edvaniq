using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;

using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Edvaniq.Testing;

// Planning's list of deleted learning goals, only for the token of the client
public sealed class DeletedGoalsStub(string client) : HttpMessageHandler
{
    private readonly ConcurrentQueue<(DateTime DeletedAt, Dictionary<string, object> Body)> goals = new();

    // The since of every request
    public ConcurrentQueue<DateTime> Asked { get; } = new();

    // Anything but OK comes without a body
    public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

    // Without a choice the field is missing
    public void Delete(string userId, Guid id, DateTime deletedAt, bool? deleteOwnCards = null)
    {
        var body = new Dictionary<string, object> { ["id"] = id, ["userId"] = userId, ["deletedAt"] = deletedAt };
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

        if (request.RequestUri!.AbsolutePath != "/internal/deleted-learning-goals")
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        var since = DateTime.Parse(
            QueryHelpers.ParseQuery(request.RequestUri.Query)["since"].ToString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        Asked.Enqueue(since);
        return Status == HttpStatusCode.OK
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(goals.Where(goal => goal.DeletedAt >= since).Select(goal => goal.Body)) }
            : new HttpResponseMessage(Status);
    }
}