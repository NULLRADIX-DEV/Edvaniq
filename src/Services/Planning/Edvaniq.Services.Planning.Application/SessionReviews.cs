using Edvaniq.Services.Planning.Domain;

using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Planning.Application;

// puts the review together when a session starts, the other services say what is due
public sealed class SessionReviews(IMistakeSource mistakes, IDecayedTopicSource decayed, ILogger<SessionReviews> logger)
{
    // minutes 0: the goal has no review left today, nobody is asked
    public async Task<Review> ComposeAsync(Session session, int minutes, TodayPlanResult today, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(today);

        if (minutes <= 0)
        {
            return Review.Create(session.Id, session.OwnerId, 0, ReviewContent.Empty, ReviewSources.None);
        }

        var topics = today.GoalOfTopic.Where(topic => topic.Value == session.LearningGoalId).Select(topic => topic.Key).ToHashSet();
        var standings = today.MasteryAvailable ? today.Standings : null;
        var cards = ReviewCards.Of(today.Cards ?? DueCards.None, topics, standings);
        var missing = today.Cards is null ? ReviewSources.Cards : ReviewSources.None;

        // without LearningEngine nobody knows which topics are introduced, then only rated cards are safe
        IReadOnlyList<Mistake>? wrong = null;
        IReadOnlyList<Guid>? faded = null;
        if (standings is not null)
        {
            var wrongCall = mistakes.OfGoalAsync(session.LearningGoalId, cancellationToken);
            var fadedCall = decayed.OfGoalAsync(session.LearningGoalId, cancellationToken);
            await Task.WhenAll(wrongCall, fadedCall);
            (wrong, faded) = (await wrongCall, await fadedCall);
        }

        missing |= wrong is null ? ReviewSources.Mistakes : ReviewSources.None;
        missing |= faded is null ? ReviewSources.Decayed : ReviewSources.None;

        bool Introduced(Guid topicId) => topics.Contains(topicId) && !today.IsNew(topicId);

        // a mistake saved as a card comes with the cards
        var content = ReviewSelection.Of(
            minutes,
            cards,
            [.. (wrong ?? []).Where(entry => !entry.SavedAsCard && Introduced(entry.TopicId)).Select(entry => entry.QuestionId)],
            [.. (faded ?? []).Where(Introduced)]);
        PlanningLog.ReviewComposed(
            logger, session.Id, content.CardLimit, content.QuestionIds.Count, content.Refresh.Count, content.Minutes, missing);
        return Review.Create(session.Id, session.OwnerId, minutes, content, missing);
    }
}