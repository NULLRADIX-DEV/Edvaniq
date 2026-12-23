using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.Application;

// Asks for the review again when a source gave no answer at the start (#459)
public sealed class ReviewRenewals(ISessions sessions, SessionChanges changes, TodayPlans plans, SessionReviews reviews)
{
    // Null for a session that isn't there or isn't the user's. Nobody is asked when nothing was missing.
    public async Task<(ReviewRenewal? Result, Session? Session)> RenewAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await sessions.FindAsync(id, cancellationToken) is not { } session)
        {
            return (null, null);
        }

        if (session.RenewalRefused is { } refused)
        {
            return (refused, session);
        }

        var today = await plans.TodayWithCardsAsync(cancellationToken);
        var next = await reviews.ComposeAsync(session, session.Review!.BudgetMinutes, today, cancellationToken);
        return await changes.RenewReviewAsync(id, next, cancellationToken);
    }
}