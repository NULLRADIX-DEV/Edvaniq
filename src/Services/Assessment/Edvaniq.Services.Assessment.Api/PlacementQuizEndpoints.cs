using System.Text.Json;

using Edvaniq.Services.Assessment.Application;
using Edvaniq.Services.Assessment.Domain;

namespace Edvaniq.Services.Assessment.Api;

// The short test of a learning goal (#549), a foreign goal looks like one without topics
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
            return quiz.Status == PlacementStatus.Started
                ? Results.Ok(PlacementQuizResponse.From(goal, quiz))
                : Results.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "Der Kurztest ist gerade nicht verfügbar.",
                    extensions: new Dictionary<string, object?> { ["code"] = "notReady" });
        });

        return app;
    }

    private static IResult Invalid(string error) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["learningGoalId"] = [error] });
}

internal sealed record PlacementQuizRequest(Guid? LearningGoalId);

// Status is unavailable, available or started, only started comes with questions.
internal sealed record PlacementQuizResponse(Guid LearningGoalId, string Status, IReadOnlyList<PlacementQuestionResponse> Questions)
{
    public static PlacementQuizResponse From(Guid learningGoalId, PlacementQuiz quiz) => new(
        learningGoalId,
        JsonNamingPolicy.CamelCase.ConvertName(quiz.Status.ToString()),
        [.. (quiz.Questions ?? []).Select(entry => PlacementQuestionResponse.From(entry.Attempt, entry.Question))]);
}

// No grade before the end and no source, that would be a hint.
internal sealed record PlacementQuestionResponse(
    Guid Id, Guid TopicId, Guid QuestionId, string Type, string Text, IReadOnlyList<string> Options, bool Answered)
{
    public static PlacementQuestionResponse From(Attempt attempt, Question question) => new(
        attempt.Id, attempt.TopicId, question.Id, AttemptEndpoints.Name(question.Type), question.Text, question.Options, attempt.Answered);
}