using System.Security.Claims;
using System.Text.Json.Serialization;

using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Web;
using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.Api;

// The learning goals of the user from the token. The owner never appears in a request: it comes from the token, and the
// owner filter applies it.
internal static class LearningGoalEndpoints
{
    public static IEndpointRouteBuilder MapLearningGoalEndpoints(this IEndpointRouteBuilder app)
    {
        var goals = app.MapGroup("/learning-goals");

        // POST, because the first call creates it. Content asks for it when a text comes in (#215), with the token of the
        // user who sent the text, and keeps level and output language for the prompts (#290). A default goal nobody took
        // over has neither, Content picks its own default then.
        goals.MapPost("/default", async (ILearningGoals goals, CancellationToken cancellationToken) =>
            DefaultLearningGoalResponse.From(await goals.DefaultAsync(cancellationToken)));

        goals.MapPost("/", async (NewLearningGoal request, ILearningGoals goals, TimeProvider time, CancellationToken cancellationToken) =>
        {
            var fields = LearningGoalFields.Parse(
                request.Kind,
                request.Name,
                request.ExamType,
                request.ExamDate,
                request.Level,
                request.OutputLanguage,
                request.Goal,
                time.GetUtcNow().UtcDateTime,
                out var errors);
            if (fields is null)
            {
                return Results.ValidationProblem(errors);
            }

            var goal = await goals.CreateAsync(fields, cancellationToken);
            return Results.Created(
                $"/learning-goals/{goal.Id}", LearningGoalResponse.From(goal, await goals.DefaultIdAsync(cancellationToken), NowOf(time)));
        });

        goals.MapGet("/", async (ILearningGoals goals, TimeProvider time, CancellationToken cancellationToken) =>
        {
            var defaultId = await goals.DefaultIdAsync(cancellationToken);
            var now = NowOf(time);
            return (await goals.ListAsync(cancellationToken)).Select(goal => LearningGoalResponse.From(goal, defaultId, now));
        });

        // Flashcards asks this for today's cards. Only ids, and it must never ask Flashcards back.
        goals.MapGet("/completed", async (ILearningGoals goals, CancellationToken cancellationToken) =>
            (await goals.ListAsync(cancellationToken)).Where(goal => goal.IsCompleted).Select(goal => goal.Id));

        // Someone else's goal and one that does not exist look the same: 404.
        goals.MapGet("/{id:guid}", async (
            Guid id, ILearningGoals goals, ISessions sessions, TimeProvider time, CancellationToken cancellationToken) =>
            await goals.FindAsync(id, cancellationToken) is { } goal
                ? Results.Ok(LearningGoalResponse.From(goal, await goals.DefaultIdAsync(cancellationToken), NowOf(time)) with
                {
                    HasSessions = await sessions.AnyOfGoalAsync(id, cancellationToken),
                })
                : Results.NotFound());

        // Changes everything but the kind (#516), with the rules of POST. A kind in the body is ignored, the request has no
        // such field. The topics are Knowledge's: hiding and showing them there changes the plan (#286). Someone else's
        // goal and the default goal nobody took over are 404.
        goals.MapPut("/{id:guid}", async (Guid id, EditedLearningGoal request, ILearningGoals goals, TimeProvider time, CancellationToken cancellationToken) =>
        {
            if (await goals.FindForChangeAsync(id, cancellationToken) is not { } goal)
            {
                return Results.NotFound();
            }

            // Two edits in the same moment can still both get through, the later one wins.
            if (request.BasedOn is { } basedOn && basedOn != goal.ChangedAt)
            {
                return Results.Problem(title: ChangedElsewhere, statusCode: StatusCodes.Status409Conflict);
            }

            var now = NowOf(time);
            var fields = LearningGoalFields.Parse(
                goal.Kind!.Value.ToString(),
                request.Name,
                request.ExamType,
                request.ExamDate,
                request.Level,
                request.OutputLanguage,
                request.Goal,
                now,
                out var errors,
                goal.ExamDate);
            if (fields is null)
            {
                return Results.ValidationProblem(errors);
            }

            goal.Update(fields, now);
            return await goals.TrySaveAsync(cancellationToken)
                ? Results.Ok(LearningGoalResponse.From(goal, await goals.DefaultIdAsync(cancellationToken), now))
                : Results.NotFound();
        });

        // Ends a goal after its exam (#520), a new exam date opens it again
        goals.MapPut("/{id:guid}/completed", async (
            Guid id, ILearningGoalCompletion completion, ILearningGoals goals, TimeProvider time, CancellationToken cancellationToken) =>
            await completion.CompleteAsync(id, cancellationToken) switch
            {
                (null, _) => Results.NotFound(),
                (_, false) => Results.Problem(title: ExamNotOver, statusCode: StatusCodes.Status409Conflict),
                ({ } goal, true) => Results.Ok(LearningGoalResponse.From(goal, await goals.DefaultIdAsync(cancellationToken), NowOf(time))),
            });

        // Repeating it is no error. Without deleteOwnCards the cards the user wrote stay.
        goals.MapDelete("/{id:guid}", async (
                Guid id, bool? deleteOwnCards, ILearningGoalDeletion deletion, ICurrentUser user, CancellationToken cancellationToken) =>
            await deletion.DeleteAsync(user.Id, id, deleteOwnCards, cancellationToken) ? Results.NoContent() : Results.NotFound());

        // Only what Content needs to take a document into the goal, also for the default goal: nothing to identify the
        // learner by, no name, no free text. Someone else's goal is 404 as well.
        goals.MapGet("/{id:guid}/profile", async (Guid id, ILearningGoals goals, CancellationToken cancellationToken) =>
            await goals.FindWithDefaultAsync(id, cancellationToken) is { } goal
                ? Results.Ok(LearningGoalProfileResponse.From(goal))
                : Results.NotFound());

        // Content's worker asks before every AI step of a document, so a change of the goal counts at the next analysis.
        // Only Content's internal token gets in, no user. No gateway route leads here.
        app.MapGet("/internal/learning-goals/{id:guid}/profile", async (Guid id, IGoalProfiles profiles, CancellationToken cancellationToken) =>
                await profiles.FindAsync(id, cancellationToken) is { } goal
                    ? Results.Ok(InternalGoalProfileResponse.From(goal))
                    : Results.NotFound())
            .RequireInternalClient(ContentClient);

        // Of all users. A goal that never existed is missing like one that's still there, only a listed one is gone.
        app.MapGet("/internal/deleted-learning-goals", async (DateTime since, ClaimsPrincipal caller, IDeletedLearningGoals goals, CancellationToken cancellationToken) =>
            {
                var service = ServiceOf(caller);
                return (await goals.SinceAsync(DateTime.SpecifyKind(since, DateTimeKind.Utc), service, cancellationToken))
                    .Select(goal => DeletedLearningGoalResponse.From(goal, service));
            })
            .RequireInternalClient(ContentClient, KnowledgeClient);

        // Only for the caller itself, the token says who that is.
        app.MapPut("/internal/deleted-learning-goals/{id:guid}/confirmation", async (Guid id, ClaimsPrincipal caller, IDeletedLearningGoals goals, CancellationToken cancellationToken) =>
                await goals.ConfirmAsync(id, ServiceOf(caller), cancellationToken) ? Results.NoContent() : Results.NotFound())
            .RequireInternalClient(ContentClient, KnowledgeClient);

        return app;
    }

    public const string ContentClient = "content";

    public const string KnowledgeClient = "knowledge";

    private static GoalDataService ServiceOf(ClaimsPrincipal caller) => caller.InternalClient() switch
    {
        ContentClient => GoalDataService.Content,
        KnowledgeClient => GoalDataService.Knowledge,
        var client => throw new InvalidOperationException($"The client {client} holds no data of a learning goal."),
    };

    private const string ChangedElsewhere = "Dieses Lernziel wurde inzwischen woanders geändert.";

    private const string ExamNotOver = "Dieses Lernziel kannst du erst nach dem Prüfungstermin beenden.";

    private static DateTime NowOf(TimeProvider time) => time.GetUtcNow().UtcDateTime;
}

// Content and Knowledge read this, keep the fields.
internal sealed record DeletedLearningGoalResponse(Guid Id, string UserId, DateTime DeletedAt, bool DeleteOwnCards, bool Confirmed)
{
    public static DeletedLearningGoalResponse From(DeletedLearningGoal goal, GoalDataService service) =>
        new(goal.LearningGoalId, goal.OwnerId, goal.DeletedAt, goal.DeleteOwnCards, goal.ConfirmedAt(service) is not null);
}

// Content (PlanningLearningGoals) and Flashcards (PlanningExamDates) read this, keep the fields.
internal sealed record LearningGoalProfileResponse(Guid Id, string? Level, string? OutputLanguage, DateOnly? ExamDate)
{
    public static LearningGoalProfileResponse From(LearningGoal goal) =>
        new(goal.Id, goal.Level?.ToString(), goal.OutputLanguage, goal.ExamDate);
}

// Content's worker reads this (PlanningGoalProfiles), keep the fields.
internal sealed record InternalGoalProfileResponse(string? Level, string? OutputLanguage)
{
    public static InternalGoalProfileResponse From(LearningGoal goal) => new(goal.Level?.ToString(), goal.OutputLanguage);
}

internal sealed record DefaultLearningGoalResponse(Guid Id, string? Level, string? OutputLanguage)
{
    public static DefaultLearningGoalResponse From(LearningGoal goal) => new(goal.Id, goal.Level?.ToString(), goal.OutputLanguage);
}

// Strings, so an unknown value gets a message at its field. ExamDate as yyyy-MM-dd.
internal sealed record NewLearningGoal(
    string? Kind,
    string? Name,
    string? ExamType,
    string? ExamDate,
    string? Level,
    string? OutputLanguage,
    string? Goal);

// NewLearningGoal without the kind. BasedOn is ChangedAt as last read, null skips the check.
internal sealed record EditedLearningGoal(
    string? Name,
    string? ExamType,
    string? ExamDate,
    string? Level,
    string? OutputLanguage,
    string? Goal,
    DateTime? BasedOn = null);

// inPlan marks the goal that took over the default one, updatedAt is null until the first change
internal sealed record LearningGoalResponse(
    Guid Id,
    string Kind,
    string Name,
    string? ExamType,
    DateOnly? ExamDate,
    string? Level,
    string OutputLanguage,
    string? Goal,
    DateTime CreatedAt,
    bool InPlan,
    DateTime? UpdatedAt,
    string Status)
{
    // Only GET of a single goal looks it up
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? HasSessions { get; init; }

    public static LearningGoalResponse From(LearningGoal goal, Guid defaultId, DateTime utcNow) =>
        new(
            goal.Id,
            goal.Kind!.Value.ToString(),
            goal.Name!,
            goal.ExamType?.ToString(),
            goal.ExamDate,
            goal.Level?.ToString(),
            goal.OutputLanguage!,
            goal.Goal,
            goal.CreatedAt,
            goal.Id == defaultId,
            goal.UpdatedAt,
            goal.StatusAt(utcNow) switch
            {
                LearningGoalStatus.NeedsDecision => "needsDecision",
                LearningGoalStatus.Completed => "completed",
                _ => "active",
            });
}