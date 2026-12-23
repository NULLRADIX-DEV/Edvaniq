using Edvaniq.Services.Assessment.Domain;

namespace Edvaniq.Services.Assessment.Application;

// The flagged questions of every user, for the operator's command only
public interface IReports
{
    // Not decided yet, oldest first
    Task<IReadOnlyList<Report>> ListOpenAsync(CancellationToken cancellationToken);

    // The question is asked again and its answers count again
    Task<ReleaseResult> ReleaseAsync(Guid questionId, CancellationToken cancellationToken);

    // The question goes with its attempts for good. False if the id has no open report
    Task<bool> DeleteAsync(Guid questionId, CancellationToken cancellationToken);
}

public enum ReleaseResult
{
    NoOpenReport,
    Released,

    // Released before, the same event went out once more
    SentAgain,
}

// What the team needs to judge a question, nothing that says whose it is
public sealed record Report(
    Guid QuestionId,
    DateTime FlaggedAt,
    ReportReason? Reason,
    string Text,
    IReadOnlyList<string> Options,
    IReadOnlyList<int> RightOptions,
    string Explanation,
    string ModelId,
    string PromptVersion)
{
    public static Report Of(Question question) => new(
        question.Id,
        question.FlaggedAt ?? throw new ArgumentException("The question is not flagged.", nameof(question)),
        question.ReportReason,
        question.Text,
        question.Options,
        question.RightOptions,
        question.Explanation,
        question.ModelId,
        question.PromptVersion);
}