using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;
using Edvaniq.SharedKernel;

namespace Edvaniq.Services.Content.Api;

// POST starts a round, the worker writes it, GET tells how it went
internal static class CardRequestEndpoints
{
    public const string AiPaused = "Die KI ist gerade pausiert. Versuch es später noch einmal.";

    public static IEndpointRouteBuilder MapCardRequestEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/topics/{topicId:guid}/cards", async (Guid topicId, ICardRequests cards, CancellationToken cancellationToken) =>
            await cards.FindAsync(topicId, cancellationToken) is { } request ? Results.Ok(CardRequestResponse.From(request)) : Results.NotFound());

        app.MapPost("/topics/{topicId:guid}/cards", async (Guid topicId, ICardRequests cards, TimeProvider time, CancellationToken cancellationToken) =>
        {
            try
            {
                var (result, request) = await cards.RequestAsync(topicId, cancellationToken);
                return result switch
                {
                    CardRequestResult.TopicNotFound => Results.NotFound(),
                    CardRequestResult.NoMaterial => Results.Problem(statusCode: StatusCodes.Status409Conflict, title: CardRequest.NoMaterial),
                    CardRequestResult.AiPaused => Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: AiPaused),
                    CardRequestResult.BudgetUsedUp => Results.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: Document.AiBudgetReached),
                    CardRequestResult.QuotaUsedUp => QuotaUsedUp(time.GetUtcNow().UtcDateTime),
                    _ => Results.Json(CardRequestResponse.From(request!), statusCode: StatusCodes.Status202Accepted),
                };
            }
            catch (TopicMaterialUnavailableException)
            {
                return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: SummaryEndpoints.KnowledgeUnavailable);
            }
        });

        return app;
    }

    private static IResult QuotaUsedUp(DateTime now) => Results.Problem(
        statusCode: StatusCodes.Status429TooManyRequests,
        title: GenerationQuota.UsedUp(now),
        extensions: new Dictionary<string, object?> { ["resetsAt"] = StudyDay.NextStartUtc(now) });
}

// NewCards only comes with ready, 0 means the material gave nothing new
internal sealed record CardRequestResponse(
    Guid TopicId, string Status, int? NewCards, string? FailureCode, string? FailureReason, DateTime RequestedAt, DateTime? ReadyAt)
{
    public static CardRequestResponse From(CardRequest request)
    {
        var ready = request.Status == CardRequestStatus.Ready;
        return new(
            request.TopicId,
            request.Status.ToString().ToLowerInvariant(),
            ready ? request.NewCards : null,
            request.FailureCode?.ToString(),
            request.FailureReason,
            request.RequestedAt,
            ready ? request.ReadyAt : null);
    }
}