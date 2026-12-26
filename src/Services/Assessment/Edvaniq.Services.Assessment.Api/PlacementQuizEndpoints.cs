using System.Text.Json;

using Edvaniq.Services.Assessment.Application;
using Edvaniq.Services.Assessment.Domain;

namespace Edvaniq.Services.Assessment.Api;

// #549: a foreign goal looks like one without topics
internal static class PlacementQuizEndpoints
{
    public static IEndpointRouteBuilder MapPlacementQuizEndpoints(this IEndpointRouteBuilder app)
    {
        var placement = app.MapGroup("/quizzes/placement");

        placement.MapGet("/", async (string? learningGoalId, PlacementQuizOpener quizzes, CancellationToken cancellationToken) =>
        {
            if (!Guid.TryParse(learningGoalId, out var goal) || goal == Guid.Empty)
            {
                return Invalid(learningGoalId is null ? "Es fehlt das Lernziel." : "Das Lernziel ist keine GUID.");
            }

            return Results.Ok(PlacementQuizResponse.From(goal, await quizzes.FindAsync(goal, cancellationToken)));
        });

        placement.MapPost("/", async (PlacementQuizRequest request, PlacementQuizOpener quizzes, CancellationToken cancellationToken) =>
        {
            if (request.LearningGoalId is not { } goal || goal == Guid.Empty)
            {
                return Invalid("Es fehlt das Lernziel.");
            }

            var quiz = await quizzes.OpenAsync(goal, cancellationToken);
            return quiz.Status == PlacementStatus.Unavailable
                ? Conflict("notReady", "Der Kurztest ist gerade nicht verfügbar.")
                : Results.Ok(PlacementQuizResponse.From(goal, quiz));
        });

        // Says nothing about right or wrong.
        placement.MapPost("/questions/{id:guid}/answer", async (
            Guid id, PlacementAnswerRequest request, PlacementQuizAnswers answers, CancellationToken cancellationToken) =>
        {
            if (request.Option is null == request.Options is null)
            {
                return Invalid("Gib genau eins an: eine Antwort oder mehrere Antworten.", "option");
            }

            if (request.ResponseTimeMs is not ({ } responseTimeMs and >= 0))
            {
                return Invalid("Die Antwortzeit fehlt oder ist negativ.", "responseTimeMs");
            }

            return await answers.AnswerAsync(id, request.Options ?? [request.Option!.Value], responseTimeMs, cancellationToken) switch
            {
                PlacementAnswerOutcome.Stored => Results.NoContent(),
                PlacementAnswerOutcome.InvalidOption => Invalid("Diese Antwort gibt es bei der Frage nicht.", "option"),
                PlacementAnswerOutcome.Finished => Conflict("finished", "Der Kurztest ist schon abgeschlossen."),
                _ => Results.NotFound(),
            };
        });

        placement.MapPost("/finish", async (
            PlacementQuizRequest request, PlacementQuizAnswers answers, PlacementQuizOpener quizzes, CancellationToken cancellationToken) =>
        {
            if (request.LearningGoalId is not { } goal || goal == Guid.Empty)
            {
                return Invalid("Es fehlt das Lernziel.");
            }

            return await answers.FinishAsync(goal, cancellationToken) switch
            {
                PlacementFinishOutcome.Finished => Results.Ok(PlacementQuizResponse.From(goal, await quizzes.FindAsync(goal, cancellationToken))),
                PlacementFinishOutcome.NothingAnswered => Conflict("nothingAnswered", "Du hast noch keine Frage beantwortet."),
                _ => Results.NotFound(),
            };
        });

        return app;
    }

    private static IResult Invalid(string error, string field = "learningGoalId") =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [error] });

    private static IResult Conflict(string code, string title) => Results.Problem(
        statusCode: StatusCodes.Status409Conflict,
        title: title,
        extensions: new Dictionary<string, object?> { ["code"] = code });
}

internal sealed record PlacementQuizRequest(Guid? LearningGoalId);

internal sealed record PlacementAnswerRequest(int? Option, IReadOnlyList<int>? Options, int? ResponseTimeMs);

// Status is unavailable, available, started or finished, only the last two come with questions.
internal sealed record PlacementQuizResponse(Guid LearningGoalId, string Status, IReadOnlyList<PlacementQuestionResponse> Questions)
{
    public static PlacementQuizResponse From(Guid learningGoalId, PlacementQuiz quiz) => new(
        learningGoalId,
        JsonNamingPolicy.CamelCase.ConvertName(quiz.Status.ToString()),
        [.. (quiz.Questions ?? []).Select(entry => PlacementQuestionResponse.From(entry.Attempt, entry.Question, quiz.Status == PlacementStatus.Finished))]);
}

// Neither grade nor section before the end, both would be hints
internal sealed record PlacementQuestionResponse(
    Guid Id, Guid TopicId, Guid QuestionId, Guid DocumentId, string Type, string Text, IReadOnlyList<string> Options, bool Answered, PlacementResult? Result,
    bool AiGenerated)
{
    public static PlacementQuestionResponse From(Attempt attempt, Question question, bool finished) => new(
        attempt.Id, attempt.TopicId, question.Id, question.DocumentId, AttemptEndpoints.Name(question.Type), question.Text, question.Options, attempt.Answered,
        finished ? PlacementResult.Of(attempt, question) : null,
        AiGenerated: true);
}

// Null until the end. Correct is null and Chosen empty for a question left open.
internal sealed record PlacementResult(bool? Correct, IReadOnlyList<int> Chosen, IReadOnlyList<int> Answers, string Explanation)
{
    public static PlacementResult Of(Attempt attempt, Question question) => new(
        attempt.Correct,
        attempt.Options ?? (attempt.Option is { } option ? [option] : []),
        question.RightOptions,
        question.Explanation);
}