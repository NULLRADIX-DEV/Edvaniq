using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;

namespace Edvaniq.Services.Content.Api;

// Topic outlines for goals without material
internal static class OutlineEndpoints
{
    public const string AiPaused = "Themengerüste sind gerade pausiert. Versuch es später noch einmal.";

    public const string PlanningUnavailable = "Die Lernziele sind gerade nicht erreichbar. Versuch es gleich noch einmal.";

    public const string NoWeeks = "Gib an, wie viele Wochen du Zeit hast, oder trag beim Lernziel einen Prüfungstermin ein.";

    public const string NoGoal = "Wähle ein Lernziel.";

    public const string LessonsPaused = "Lerntexte sind gerade pausiert. Versuch es später noch einmal.";

    public const string NotReady = "Dieses Themengerüst ist noch nicht fertig oder gescheitert.";

    public const string AlreadyConfirmed = "Dieses Themengerüst ist schon mit anderen Themen bestätigt.";

    public const string GoalHasLessons = "Zu diesem Lernziel gibt es schon Lerntexte. Lösche sie, bevor du ein neues Themengerüst bestätigst.";

    public static IEndpointRouteBuilder MapOutlineEndpoints(this IEndpointRouteBuilder app)
    {
        var outlines = app.MapGroup("/outlines");

        outlines.MapGet("/{id:guid}", async (Guid id, ITopicOutlines outlines, CancellationToken cancellationToken) =>
            await outlines.FindAsync(id, cancellationToken) is { } outline
                ? Results.Ok(OutlineResponse.From(outline))
                : Results.NotFound());

        // The newest outline of a goal, so the page finds it again
        outlines.MapGet("/", async (Guid? learningGoalId, ITopicOutlines outlines, CancellationToken cancellationToken) =>
            learningGoalId is not { } goalId
                ? Results.ValidationProblem(new Dictionary<string, string[]> { ["learningGoalId"] = [NoGoal] })
                : await outlines.NewestAsync(goalId, cancellationToken) is { } outline
                    ? Results.Ok(OutlineResponse.From(outline))
                    : Results.NotFound());

        // A used up daily quota doesn't matter here, the learning texts wait for it.
        outlines.MapPut("/{id:guid}/confirmation", async (
            Guid id,
            OutlineConfirmationRequest request,
            ITopicOutlines outlines,
            IAiSwitch aiSwitch,
            IAiBudget budget,
            CancellationToken cancellationToken) =>
        {
            var check = OutlineConfirmation.Check(request.Topics);
            if (check.Topics is not { } topics)
            {
                return Results.ValidationProblem(
                    new Dictionary<string, string[]>(check.Errors),
                    extensions: check.Code is { } code ? new Dictionary<string, object?> { ["code"] = code } : null);
            }

            // Repeating a confirmation starts nothing new, so it works while the AI is paused
            if (await outlines.FindAsync(id, cancellationToken) is { Outline: { Status: OutlineStatus.Ready, ConfirmedAt: null } })
            {
                if (await aiSwitch.IsPausedAsync(cancellationToken))
                {
                    return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: LessonsPaused);
                }

                if (await BudgetRefusal.OfAsync(budget, cancellationToken) is { } refused)
                {
                    return refused;
                }
            }

            try
            {
                var (result, outline) = await outlines.ConfirmAsync(id, topics, cancellationToken);
                return result switch
                {
                    OutlineConfirmResult.Confirmed => Results.Ok(OutlineResponse.From(outline!)),
                    OutlineConfirmResult.NotReady => Conflict(NotReady, "notReady"),
                    OutlineConfirmResult.AlreadyConfirmed => Conflict(AlreadyConfirmed, "alreadyConfirmed"),
                    OutlineConfirmResult.GoalHasLessons => Conflict(GoalHasLessons, "goalHasLessons"),
                    _ => Results.NotFound(),
                };
            }
            catch (LearningGoalDeletedException)
            {
                return Results.NotFound();
            }
        });

        // Weeks sent along win, else the time to the exam counts. A direct one needs none.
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
                errors["learningGoalId"] = [NoGoal];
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

            var weeks = request.Direct ? TopicOutline.DirectWeeks : request.Weeks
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
                var outline = await outlines.RequestAsync(found.Id, subject, goal, duration, request.Direct, cancellationToken);
                return Results.Json(OutlineResponse.From(new OutlineView(outline, [])), statusCode: StatusCodes.Status202Accepted);
            }
            catch (LearningGoalDeletedException)
            {
                return Results.NotFound();
            }
        });

        return app;
    }

    private static IResult Conflict(string title, string code) =>
        Results.Problem(
            statusCode: StatusCodes.Status409Conflict, title: title, extensions: new Dictionary<string, object?> { ["code"] = code });
}

internal sealed record OutlineRequest(Guid? LearningGoalId, string? Subject, string? Goal, int? Weeks, bool Direct = false);

internal sealed record OutlineConfirmationRequest(IReadOnlyList<ConfirmedTopic?>? Topics);

// Topics are the confirmed ones once ConfirmedAt is set. Areas only come with the status unclear.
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
    DateTime? ReadyAt,
    DateTime? ConfirmedAt,
    bool Direct,
    IReadOnlyList<string> Areas)
{
    public static OutlineResponse From(OutlineView view) => From(view.Outline, view.Lessons.ToDictionary(lesson => lesson.Position));

    private static OutlineResponse From(TopicOutline outline, Dictionary<int, LessonState> lessons) => new(
        outline.Id,
        outline.LearningGoalId,
        outline.Subject,
        outline.Goal,
        outline.Weeks,
        outline.AreasJson is null ? outline.Status.ToString().ToLowerInvariant() : "unclear",
        [.. outline.TopicList().Select((topic, position) => new OutlineTopicResponse(
            topic.Name, topic.Subtopics, Lesson.GenerationsFor(topic), LessonResponse.From(lessons.GetValueOrDefault(position))))],
        outline.FailureCode?.ToString(),
        outline.FailureReason,
        AiGenerated: true,
        outline.Model,
        outline.PromptVersion,
        outline.CreatedAt,
        outline.ReadyAt,
        outline.ConfirmedAt,
        outline.Direct,
        outline.AreaList());
}

// Generations is what the learning text and its questions take from the daily quota.
internal sealed record OutlineTopicResponse(string Name, IReadOnlyList<string> Subtopics, int Generations, LessonResponse? Lesson);

// Status: waiting, writing, questions, ready, failed. WaitsFor while waiting: turn, quota, ai
internal sealed record LessonResponse(
    Guid DocumentId, string Status, string? WaitsFor, DateTime? StartsAt, string? FailureCode, string? FailureReason)
{
    public static LessonResponse? From(LessonState? lesson) => lesson is null ? null : new(
        lesson.DocumentId,
        lesson.Status switch
        {
            DocumentStatus.Uploaded => lesson.Writing ? "writing" : "waiting",
            DocumentStatus.Analyzing => "questions",
            DocumentStatus.Ready => "ready",
            _ => "failed",
        },
        lesson.Wait?.Reason.ToString().ToLowerInvariant(),
        lesson.Wait?.StartsAt,
        lesson.FailureCode?.ToString(),
        lesson.FailureReason);
}