using Edvaniq.Services.Assessment.Application;
using Edvaniq.Services.Assessment.Domain;

using Microsoft.AspNetCore.Mvc;

namespace Edvaniq.Services.Assessment.Api;

// The answers given on a block of the plan and in its sessions (#403), for Planning's session result. Block and session
// ids come from Planning, Assessment only uses them as keys with the owner from the token.
internal static class AnswerEndpoints
{
    // More than a block's sessions ever are: one per break-off, and a block's quiz has at most BlockQuizOpener.MaxSize
    // questions.
    public const int MaxSessions = 20;

    public const int DefaultMistakes = 10;

    public const int MaxMistakes = 20;

    public static IEndpointRouteBuilder MapAnswerEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/answers", async (
            Guid? blockId, [FromQuery(Name = "sessionId")] Guid[]? sessionIds, IAttempts attempts, CancellationToken cancellationToken) =>
        {
            var sessions = sessionIds?.Distinct().ToList() ?? [];
            if (blockId is null && sessions.Count == 0)
            {
                return Invalid("blockId", "Es fehlen Block und Session.");
            }

            if (sessions.Count > MaxSessions)
            {
                return Invalid("sessionId", $"Höchstens {MaxSessions} Sessions.");
            }

            var answered = await attempts.AnsweredInAsync(blockId, sessions, cancellationToken);
            return Results.Ok(new AnswerListResponse(
                [.. answered.Select(AnswerEntry.From)]));
        });

        // #456: the review block of the plan asks for the latest mistakes of a goal.
        app.MapGet("/answers/mistakes", async (string? learningGoalId, int? limit, IAttempts attempts, CancellationToken cancellationToken) =>
        {
            if (!Guid.TryParse(learningGoalId, out var goal))
            {
                return Invalid("learningGoalId", learningGoalId is null ? "Es fehlt das Lernziel." : "Das Lernziel ist keine GUID.");
            }

            if (limit is < 1 or > MaxMistakes)
            {
                return Invalid("limit", $"Zwischen 1 und {MaxMistakes}.");
            }

            var mistakes = await attempts.MistakesAsync(goal, limit ?? DefaultMistakes, cancellationToken);
            return Results.Ok(new MistakeListResponse(
                [.. mistakes.Select(mistake => new MistakeEntry(
                    mistake.QuestionId, mistake.TopicId, mistake.AnswerId, mistake.AnsweredAt, mistake.SavedAsCard))]));
        });

        return app;
    }

    private static IResult Invalid(string field, string error) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [error] });
}

// An object, not a bare list, so fields can be added later. AnswerId is the answerId of the learning record, Correct
// false also for a shown solution, AnsweredAt UTC.
internal sealed record AnswerListResponse(IReadOnlyList<AnswerEntry> Answers);

// Kind is quiz or review for the block's questions, check for the check questions of a session.
internal sealed record AnswerEntry(Guid AnswerId, Guid TopicId, bool Correct, DateTime AnsweredAt, string Kind)
{
    public static AnswerEntry From(AnsweredAttempt answered) => new(
        answered.Attempt.Id,
        answered.Attempt.TopicId,
        answered.Attempt.Correct == true,
        answered.Attempt.AnsweredAt!.Value,
        answered.Kind switch
        {
            BlockQuizKind.Topic => "quiz",
            BlockQuizKind.Review => "review",
            _ => "check",
        });
}

internal sealed record MistakeListResponse(IReadOnlyList<MistakeEntry> Questions);

internal sealed record MistakeEntry(Guid QuestionId, Guid TopicId, Guid AnswerId, DateTime AnsweredAt, bool SavedAsCard);