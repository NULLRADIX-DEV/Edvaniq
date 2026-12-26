using System.Text.Json;
using System.Text.Json.Serialization;

using Edvaniq.Services.Assessment.Application;
using Edvaniq.Services.Assessment.Domain;

namespace Edvaniq.Services.Assessment.Api;

// Asking a question of a topic and answering it. The solution only comes with the grade, and showing the solution is an
// answer too, graded wrong. The owner never appears in a request: it comes from the token, and someone else's topic or
// attempt looks like none.
internal static class AttemptEndpoints
{
    public static IEndpointRouteBuilder MapAttemptEndpoints(this IEndpointRouteBuilder app)
    {
        var attempts = app.MapGroup("/attempts");

        attempts.MapPost("/", async (AskRequest request, Quiz quiz, CancellationToken cancellationToken) =>
        {
            if (request.TopicId is not { } topicId)
            {
                return Invalid(nameof(request.TopicId), "Es fehlt das Thema.");
            }

            var asked = await quiz.AskAsync(topicId, cancellationToken);
            return asked.Outcome switch
            {
                AskOutcome.UnknownTopic => Results.NotFound(),

                // The questions come some time after the topics, the client says so and asks again later.
                AskOutcome.NoQuestions => Results.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "Zu diesem Thema gibt es noch keine Fragen."),
                _ => Results.Created(
                    $"/attempts/{asked.Attempt!.Id}", AskedResponse.From(asked.Attempt, asked.Question!) with { Repeated = asked.Repeated }),
            };
        });

        attempts.MapPost("/{id:guid}/answer", async (Guid id, AnswerRequest request, Quiz quiz, CancellationToken cancellationToken) =>
        {
            var reveal = request.ShowSolution == true;
            if ((request.Option is not null ? 1 : 0) + (request.Options is not null ? 1 : 0) + (reveal ? 1 : 0) != 1)
            {
                return Invalid(nameof(request.Option), "Gib genau eins an: eine Antwort, mehrere Antworten oder „Lösung anzeigen“.");
            }

            if (request.ResponseTimeMs is not ({ } responseTimeMs and >= 0))
            {
                return Invalid(nameof(request.ResponseTimeMs), "Die Antwortzeit fehlt oder ist negativ.");
            }

            var graded = reveal
                ? await quiz.RevealAsync(id, responseTimeMs, cancellationToken)
                : await quiz.AnswerAsync(id, request.Options ?? [request.Option!.Value], responseTimeMs, cancellationToken);
            return graded.Outcome switch
            {
                GradeOutcome.NotFound => Results.NotFound(),
                GradeOutcome.InvalidOption => Invalid(nameof(request.Option), "Diese Antwort gibt es bei der Frage nicht."),
                _ => Results.Ok(GradedResponse.From(graded.Attempt!, graded.Question!)),
            };
        });

        // Asked by Flashcards with the user's token (#450).
        attempts.MapPost("/{id:guid}/card", async (Guid id, QuestionCards cards, CancellationToken cancellationToken) =>
        {
            var content = await cards.SaveAsync(id, cancellationToken);
            return content.Outcome switch
            {
                CardContentOutcome.Saved => Results.Ok(CardContentResponse.From(content.Question!, content.TopicId)),
                CardContentOutcome.NotWrong => Conflict("notWrong", "Als Karte speichern geht nur bei falsch beantworteten Fragen."),
                CardContentOutcome.Flagged => Conflict("flagged", "Du hast diese Frage gemeldet. Sie lässt sich nicht als Karte speichern."),
                _ => Results.NotFound(),
            };
        });

        // Two or three questions for a new topic. With a session every call brings the same ones (#1164).
        app.MapPost("/check-questions", async (CheckRequest request, Quiz quiz, CancellationToken cancellationToken) =>
        {
            if (request.TopicId is not { } topicId)
            {
                return Invalid(nameof(request.TopicId), "Es fehlt das Thema.");
            }

            var check = await quiz.CheckAsync(topicId, request.SessionId, request.StartedOnly == true, cancellationToken);
            return check.Outcome switch
            {
                CheckOutcome.UnknownTopic => Results.NotFound(),
                _ => Results.Ok(new CheckResponse(
                    topicId,
                    check.Outcome switch
                    {
                        CheckOutcome.Ready => "ready",
                        CheckOutcome.NotStarted => "notStarted",
                        _ => "notReady",
                    },
                    [.. check.Asked.Select(asked => QuizQuestionResponse.From(AskedResponse.From(asked.Attempt, asked.Question), asked.Attempt.Correct))])),
            };
        });

        return app;
    }

    private static IResult Invalid(string field, string error) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [error] });

    private static IResult Conflict(string code, string detail) => Results.Problem(
        statusCode: StatusCodes.Status409Conflict,
        detail: detail,
        extensions: new Dictionary<string, object?> { ["code"] = code });

    internal static string Name(QuestionType type) => JsonNamingPolicy.CamelCase.ConvertName(type.ToString());
}

internal sealed record AskRequest(Guid? TopicId);

// StartedOnly: only the questions the session already has, none are made.
internal sealed record CheckRequest(Guid? TopicId, Guid? SessionId, bool? StartedOnly);

// AiGenerated is always true, every question comes from Content's analysis
// Without the solution, that comes with the grade. Type is singleChoice, multipleChoice or trueFalse. Repeated only on
// POST /attempts: true when the user answered the question recently and the topic has no other left (#387).
internal sealed record AskedResponse(
    Guid Id,
    Guid TopicId,
    Guid QuestionId,
    string Type,
    string Text,
    IReadOnlyList<string> Options,
    int Difficulty,
    QuestionSource Source,
    bool AiGenerated,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Repeated = null)
{
    public static AskedResponse From(Attempt attempt, Question question) =>
        new(attempt.Id, attempt.TopicId, question.Id, AttemptEndpoints.Name(question.Type), question.Text, question.Options, question.Difficulty,
            QuestionSource.Of(question), AiGenerated: true);
}

// Where a question comes from (#349): Content's document and section, and the model and prompt version that made it.
// Title, pages and origin are Content's, the client gets them there (GET /documents, GET /documents/{id}/sections).
internal sealed record QuestionSource(Guid DocumentId, Guid SectionId, string Model, string PromptVersion)
{
    public static QuestionSource Of(Question question) => new(question.DocumentId, question.SectionId, question.ModelId, question.PromptVersion);
}

// Answers are the texts of all right options.
internal sealed record CardContentResponse(
    Guid QuestionId, Guid TopicId, string Text, IReadOnlyList<string> Answers, string Explanation, QuestionSource Source, bool AiGenerated)
{
    public static CardContentResponse From(Question question, Guid topicId) => new(
        question.Id,
        topicId,
        question.Text,
        [.. question.RightOptions.Select(option => question.Options[option])],
        question.Explanation,
        QuestionSource.Of(question),
        AiGenerated: true);
}

// Status is ready with questions, notReady or notStarted without.
internal sealed record CheckResponse(Guid TopicId, string Status, IReadOnlyList<QuizQuestionResponse> Questions);

// Exactly one of Option (single choice, true/false), Options (multiple choice, order doesn't matter) or ShowSolution.
// ResponseTimeMs: the time the client measured from showing the question to the answer, in milliseconds.
internal sealed record AnswerRequest(int? Option, IReadOnlyList<int>? Options, bool? ShowSolution, int? ResponseTimeMs);

// Id is the answerId of the learning record. Option or Options is what was chosen, both null when the solution was
// shown (Revealed). Answers are all right options, Answer is the lowest of them.
internal sealed record GradedResponse(
    Guid Id,
    Guid TopicId,
    Guid QuestionId,
    string Type,
    int? Option,
    IReadOnlyList<int>? Options,
    bool Revealed,
    bool Correct,
    int Answer,
    IReadOnlyList<int> Answers,
    string Explanation,
    int ResponseTimeMs,
    DateTime AnsweredAt,
    bool AiGenerated)
{
    public static GradedResponse From(Attempt attempt, Question question) =>
        new(
            attempt.Id,
            attempt.TopicId,
            question.Id,
            AttemptEndpoints.Name(question.Type),
            attempt.Option,
            attempt.Options,
            attempt.Revealed,
            attempt.Correct!.Value,
            question.Answer,
            question.RightOptions,
            question.Explanation,
            attempt.ResponseTimeMs!.Value,
            attempt.AnsweredAt!.Value,
            AiGenerated: true);
}