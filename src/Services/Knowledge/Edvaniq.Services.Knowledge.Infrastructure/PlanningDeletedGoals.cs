using System.Net.Http.Json;

namespace Edvaniq.Services.Knowledge.Infrastructure;

// GET /internal/deleted-learning-goals of Planning, of all users, with the service's own token.
public sealed class PlanningDeletedGoals(HttpClient http)
{
    public static readonly Uri Address = new("https+http://planning-api");

    public async Task<IReadOnlyList<DeletedGoal>> SinceAsync(DateTime since, CancellationToken cancellationToken) =>
        await http.GetFromJsonAsync<List<DeletedGoal>>(
            new Uri($"internal/deleted-learning-goals?since={Uri.EscapeDataString(since.ToString("O"))}", UriKind.Relative), cancellationToken)
        ?? throw new InvalidDataException("Planning answered without a list.");
}

// Without DeleteOwnCards the cards the user wrote stay.
public sealed record DeletedGoal(Guid Id, string UserId, bool? DeleteOwnCards = null);