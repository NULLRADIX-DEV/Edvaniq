using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;

namespace Edvaniq.Services.Content.Api;

// The summary of a topic in one length (#344). POST asks for it: the worker makes it once, the client reads it with GET
// until it is ready. The owner comes from the token, Knowledge decides whether the topic is the caller's.
internal static class SummaryEndpoints
{
    public const string NoMaterial = TopicSummary.NoMaterial;

    public const string AiPaused = "Zusammenfassungen sind gerade pausiert. Versuch es später noch einmal.";

    public const string KnowledgeUnavailable = "Die Themen sind gerade nicht erreichbar. Versuch es gleich noch einmal.";

    public static IEndpointRouteBuilder MapSummaryEndpoints(this IEndpointRouteBuilder app)
    {
        var summaries = app.MapGroup("/topics/{topicId:guid}/summaries");

        summaries.MapGet("/{length}", async (Guid topicId, string length, ITopicSummaries summaries, CancellationToken cancellationToken) =>
            LengthOf(length) is not { } parsed
                ? UnknownLength()
                : await summaries.FindAsync(topicId, parsed, cancellationToken) is { } view
                    ? Results.Ok(SummaryResponse.From(view))
                    : Results.NotFound());

        // A ready or pending summary comes back as it is, a failed one goes to the worker again. Only a new or retried one
        // needs the AI: no job for it while it is paused or this month's budget is used up, unless it is the demo's (#413).
        summaries.MapPost("/{length}", async (
            Guid topicId,
            string length,
            ITopicSummaries summaries,
            IAiSwitch aiSwitch,
            IAiBudget budget,
            CancellationToken cancellationToken) =>
        {
            if (LengthOf(length) is not { } parsed)
            {
                return UnknownLength();
            }

            var existing = await summaries.FindAsync(topicId, parsed, cancellationToken);
            var ai = existing?.Summary.Status is SummaryStatus.Ready or SummaryStatus.Pending ? AiState.Running
                : await aiSwitch.IsPausedAsync(cancellationToken) ? AiState.Paused
                : (await budget.StateAsync(cancellationToken)).Exhausted ? AiState.BudgetUsedUp
                : AiState.Running;

            try
            {
                var (result, view) = await summaries.RequestAsync(topicId, parsed, ai, cancellationToken);
                return result switch
                {
                    SummaryRequestResult.TopicNotFound => Results.NotFound(),
                    SummaryRequestResult.NoMaterial => Results.Problem(statusCode: StatusCodes.Status409Conflict, title: NoMaterial),
                    SummaryRequestResult.AiPaused => Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: AiPaused),
                    SummaryRequestResult.BudgetUsedUp => Results.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: Document.AiBudgetReached),
                    SummaryRequestResult.Existing when view!.Summary.Status == SummaryStatus.Ready => Results.Ok(SummaryResponse.From(view)),
                    _ => Results.Json(SummaryResponse.From(view!), statusCode: StatusCodes.Status202Accepted),
                };
            }
            catch (TopicMaterialUnavailableException)
            {
                return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: KnowledgeUnavailable);
            }
        });

        summaries.MapPost("/{length}/flag", async (
            Guid topicId, string length, FlagRequest? request, ITopicSummaries summaries, CancellationToken cancellationToken) =>
        {
            if (LengthOf(length) is not { } parsed)
            {
                return UnknownLength();
            }

            if (!FlagRequest.TryGetReason(request, out var reason))
            {
                return FlagRequest.Invalid();
            }

            return await summaries.FlagAsync(topicId, parsed, reason, cancellationToken) ? Results.NoContent() : Results.NotFound();
        });

        return app;
    }

    private static SummaryLength? LengthOf(string length) => length switch
    {
        "short" => SummaryLength.Short,
        "standard" => SummaryLength.Standard,
        "detailed" => SummaryLength.Detailed,
        _ => null,
    };

    private static IResult UnknownLength() => Results.ValidationProblem(
        new Dictionary<string, string[]> { ["length"] = ["Die Länge ist short, standard oder detailed."] });
}

// Status is pending, ready, failed or flagged, the text only comes with a ready one
internal sealed record SummaryResponse(
    Guid TopicId,
    string Length,
    string Status,
    string? Text,
    string? FailureCode,
    string? FailureReason,
    bool AiGenerated,
    string? Model,
    string? PromptVersion,
    DateTime CreatedAt,
    DateTime? ReadyAt,
    IReadOnlyList<SourceResponse> Sources)
{
    public static SummaryResponse From(SummaryView view)
    {
        var summary = view.Summary;
        if (summary.FlaggedAt is not null)
        {
            return new(
                summary.TopicId,
                summary.Length.ToString().ToLowerInvariant(),
                "flagged",
                Text: null,
                FailureCode: null,
                FailureReason: null,
                AiGenerated: true,
                Model: null,
                PromptVersion: null,
                summary.CreatedAt,
                summary.ReadyAt,
                Sources: []);
        }

        return new(
            summary.TopicId,
            summary.Length.ToString().ToLowerInvariant(),
            summary.Status.ToString().ToLowerInvariant(),
            summary.Text,
            summary.FailureCode?.ToString(),
            summary.FailureReason,
            AiGenerated: true,
            summary.Model,
            summary.PromptVersion,
            summary.CreatedAt,
            summary.ReadyAt,
            [.. view.Sources.Select(source => new SourceResponse(source.DocumentId, source.DocumentTitle, source.PageFrom, source.PageTo, Origins.Name(source.Origin), source.SectionId))]);
    }
}

// The pages are null for pasted text. Origin is material or synthetic (Origins). SectionId is the first section of the
// document the summary rests on, so a client can open the source of a pasted text at it.
internal sealed record SourceResponse(Guid DocumentId, string DocumentTitle, int? PageFrom, int? PageTo, string Origin, Guid SectionId);