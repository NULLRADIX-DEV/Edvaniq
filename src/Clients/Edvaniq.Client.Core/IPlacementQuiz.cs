namespace Edvaniq.Client.Core;

// #552: the short test of a learning goal, in Assessment.
public interface IPlacementQuiz
{
    // Never starts one.
    Task<CallOutcome<PlacementQuiz>> FindAsync(Guid learningGoalId, CancellationToken cancellationToken = default);

    // Brings the same questions each time. NotReady while there is no test for the goal.
    Task<CallOutcome<PlacementQuiz>> StartAsync(Guid learningGoalId, CancellationToken cancellationToken = default);

    // The first answer counts, and nothing says if it was right. NotReady once the test is finished.
    Task<CallOutcome<bool>> AnswerAsync(
        PlacementQuestion question, IReadOnlyList<int> chosen, int responseTimeMs, CancellationToken cancellationToken = default);

    // Works with open questions, but not without a single answer: NotReady.
    Task<CallOutcome<PlacementQuiz>> FinishAsync(Guid learningGoalId, CancellationToken cancellationToken = default);
}

public enum PlacementStatus
{
    Unavailable,
    Available,
    Started,
    Finished,
}

// A finished one loses its questions after a while.
public sealed record PlacementQuiz(PlacementStatus Status, IReadOnlyList<PlacementQuestion> Questions)
{
    public bool IsOffered => Status is PlacementStatus.Available or PlacementStatus.Started;
}

// Id is what the answer goes to. Result only comes with a finished test.
public sealed record PlacementQuestion(
    Guid Id,
    Guid QuestionId,
    string? Type,
    MarkdownText Text,
    IReadOnlyList<MarkdownText> Options,
    bool Answered,
    Guid? DocumentId = null,
    PlacementResult? Result = null)
{
    public bool IsMultipleChoice => Type == QuestionTypes.MultipleChoice;

    public bool IsKnownType => Type is null or QuestionTypes.SingleChoice or QuestionTypes.MultipleChoice or QuestionTypes.TrueFalse;
}

// Correct is null for a question left open.
public sealed record PlacementResult(bool? Correct, IReadOnlyList<int> Chosen, IReadOnlyList<int> Answers, MarkdownText Explanation);