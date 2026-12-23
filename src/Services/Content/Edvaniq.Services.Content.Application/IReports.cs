using Edvaniq.Services.Content.Domain;

namespace Edvaniq.Services.Content.Application;

// The flagged summaries of every user, for the operator's command only
public interface IReports
{
    // Oldest first
    Task<IReadOnlyList<Report>> ListOpenAsync(CancellationToken cancellationToken);

    // The user sees the same text again. False if the id has no open report
    Task<bool> ReleaseAsync(Guid summaryId, CancellationToken cancellationToken);

    // The next request asks the AI for a new one. False if the id has no open report
    Task<bool> DeleteAsync(Guid summaryId, CancellationToken cancellationToken);
}

// What the team needs to judge a summary, nothing that says whose it is or what topic it belongs to
public sealed record Report(
    Guid SummaryId, DateTime FlaggedAt, ReportReason? Reason, SummaryLength Length, string Text, string Model, string PromptVersion);