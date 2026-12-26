using System.Net.Http.Json;

namespace Edvaniq.Services.Knowledge.Infrastructure;

// /internal/deleted-learning-goals of Planning, of all users, with the service's own token.
public sealed class PlanningDeletedGoals(HttpClient http)
{
    public static readonly Uri Address = new("https+http://planning-api");

    public async Task<IReadOnlyList<DeletedGoal>> SinceAsync(DateTime since, CancellationToken cancellationToken) =>
        await http.GetFromJsonAsync<List<DeletedGoal>>(
            new Uri($"internal/deleted-learning-goals?since={Uri.EscapeDataString(since.ToString("O"))}", UriKind.Relative), cancellationToken)
        ?? throw new InvalidDataException("Planning answered without a list.");

    public async Task ConfirmAsync(Guid id, CancellationToken cancellationToken)
    {
        using var response = await http.PutAsync(new Uri($"internal/deleted-learning-goals/{id}/confirmation", UriKind.Relative), null, cancellationToken);
        response.EnsureSuccessStatusCode();
    }
}

// Without DeleteOwnCards the cards the user wrote stay. Confirmed is about this service.
public sealed record DeletedGoal(Guid Id, string UserId, bool? DeleteOwnCards = null, bool? Confirmed = null);