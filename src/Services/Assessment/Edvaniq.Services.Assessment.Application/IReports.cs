using Edvaniq.Services.Assessment.Domain;

namespace Edvaniq.Services.Assessment.Application;

// The flagged questions of every user, for the operator's command only
public interface IReports
{
    // Not handled yet, oldest first
    Task<IReadOnlyList<Report>> ListOpenAsync(CancellationToken cancellationToken);

    // False if the id has no open report. The question stays paused for its user.
    Task<bool> HandleAsync(Guid questionId, CancellationToken cancellationToken);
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