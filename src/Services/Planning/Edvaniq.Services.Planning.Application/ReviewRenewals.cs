using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.Application;

// #459: asks again for a review with a source missing
public sealed class ReviewRenewals(ISessions sessions, SessionChanges changes, TodayPlans plans, SessionReviews reviews)
{
    // Null for a session that isn't there or isn't the user's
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