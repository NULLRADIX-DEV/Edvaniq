using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;

namespace Edvaniq.Services.Content.Api;

// A topic outline for a goal without material. POST asks, the worker writes, GET reads it.
internal static class OutlineEndpoints
{
    public const string AiPaused = "Themengerüste sind gerade pausiert. Versuch es später noch einmal.";

    public const string PlanningUnavailable = "Die Lernziele sind gerade nicht erreichbar. Versuch es gleich noch einmal.";

    public const string NoWeeks = "Gib an, wie viele Wochen du Zeit hast, oder trag beim Lernziel einen Prüfungstermin ein.";

    public static IEndpointRouteBuilder MapOutlineEndpoints(this IEndpointRouteBuilder app)
    {
        var outlines = app.MapGroup("/outlines");

        outlines.MapGet("/{id:guid}", async (Guid id, ITopicOutlines outlines, CancellationToken cancellationToken) =>
            await outlines.FindAsync(id, cancellationToken) is { } outline
                ? Results.Ok(OutlineResponse.From(outline))
                : Results.NotFound());

        // Weeks sent along win, else the time to the exam of the goal counts.
        outlines.MapPost("/", async (
            OutlineRequest request,
            ILearningGoals goals,
            ITopicOutlines outlines,
            IAiSwitch aiSwitch,
            IAiBudget budget,
            IPageQuota pages,
            IGenerationQuota generations,
            ICurrentUser user,
            TimeProvider time,
            CancellationToken cancellationToken) =>
        {
            var subject = request.Subject?.Trim() ?? "";
            var goal = string.IsNullOrWhiteSpace(request.Goal) ? null : request.Goal.Trim();
            var errors = new Dictionary<string, string[]>();
            if (request.LearningGoalId is not { } goalId || goalId == Guid.Empty)
            {
                errors["learningGoalId"] = ["Wähle ein Lernziel."];
            }

            if (subject.Length is 0 or > TopicOutline.SubjectMaxLength)
            {
                errors["subject"] = [$"Gib ein Fach mit höchstens {TopicOutline.SubjectMaxLength} Zeichen an."];
            }

            if (goal?.Length > TopicOutline.GoalMaxLength)
            {
                errors["goal"] = [$"Das Ziel darf höchstens {TopicOutline.GoalMaxLength} Zeichen lang sein."];
            }

            if (request.Weeks is < 1 or > TopicOutline.MaxWeeks)
            {
                errors["weeks"] = [$"Die Wochen liegen zwischen 1 und {TopicOutline.MaxWeeks}."];
            }

            // Only the local list, the worker asks the classifier
            if (ModerationCheck.HitsLocalList(subject))
            {
                errors["subject"] = [TopicOutline.RequestInappropriate];
            }

            if (goal is not null && ModerationCheck.HitsLocalList(goal))
            {
                errors["goal"] = [TopicOutline.RequestInappropriate];
            }

            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            LearningGoalInfo? found;
            try
            {
                found = await goals.FindAsync(request.LearningGoalId!.Value, cancellationToken);
            }
            catch (LearningGoalUnavailableException)
            {
                return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: PlanningUnavailable);
            }

            if (found is null)
            {
                return Results.NotFound();
            }

            var weeks = request.Weeks
                ?? (found.ExamDate is { } exam ? TopicOutline.WeeksUntil(exam, time.GetUtcNow().UtcDateTime) : null);
            if (weeks is not { } duration)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["weeks"] = [NoWeeks] });
            }

            if (await aiSwitch.IsPausedAsync(cancellationToken))
            {
                return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: AiPaused);
            }

            if (await BudgetRefusal.OfAsync(budget, cancellationToken) is { } refused)
            {
                return refused;
            }

            if (await QuotaEndpoints.RefusalAsync(pages, generations, user, null, time, cancellationToken, askPages: false) is { } overQuota)
            {
                return overQuota;
            }

            try
            {
                var outline = await outlines.RequestAsync(found.Id, subject, goal, duration, cancellationToken);
                return Results.Json(OutlineResponse.From(outline), statusCode: StatusCodes.Status202Accepted);
            }
            catch (LearningGoalDeletedException)
            {
                return Results.NotFound();
            }
        });

        return app;
    }
}

internal sealed record OutlineRequest(Guid? LearningGoalId, string? Subject, string? Goal, int? Weeks);

// Status is pending, ready or failed. A failed one names code and text from the fixed list.
internal sealed record OutlineResponse(
    Guid Id,
    Guid LearningGoalId,
    string Subject,
    string? Goal,
    int Weeks,
    string Status,
    IReadOnlyList<OutlineTopicResponse> Topics,
    string? FailureCode,
    string? FailureReason,
    bool AiGenerated,
    string? Model,
    string? PromptVersion,
    DateTime CreatedAt,
    DateTime? ReadyAt)
{
    public static OutlineResponse From(TopicOutline outline) => new(
        outline.Id,
        outline.LearningGoalId,
        outline.Subject,
        outline.Goal,
        outline.Weeks,
        outline.Status.ToString().ToLowerInvariant(),
        [.. outline.TopicList().Select(topic => new OutlineTopicResponse(topic.Name, topic.Subtopics))],
        outline.FailureCode?.ToString(),
        outline.FailureReason,
        AiGenerated: true,
        outline.Model,
        outline.PromptVersion,
        outline.CreatedAt,
        outline.ReadyAt);
}

internal sealed record OutlineTopicResponse(string Name, IReadOnlyList<string> Subtopics);