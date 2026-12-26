using Edvaniq.Services.LearningEngine.Domain;

namespace Edvaniq.Services.LearningEngine.Application;

// The mastery and state of the current user's topics. The owner filter keeps other users' topics and records out.
// The lists leave hidden topics out (#390), the single topic not.
public interface IMasteries
{
    // Null if the user doesn't know the topic (yet): someone else's and an unknown one look the same. A hidden one is
    // there, asked for by its id.
    Task<TopicMastery?> FindAsync(Guid topicId, CancellationToken cancellationToken);

    // Every topic the user knows, or those of one learning goal, practised or not, ordered by id. Someone else's
    // learning goal and one without topics both give an empty list.
    Task<IReadOnlyList<TopicMastery>> ListAsync(Guid? learningGoalId, CancellationToken cancellationToken);

    // The topics of one learning goal that were secure at their last answer and have decayed since
    // (TopicStates.Decayed), the lowest mastery first.
    Task<IReadOnlyList<DecayedTopicMastery>> DecayedAsync(Guid learningGoalId, CancellationToken cancellationToken);

    // The weaknesses, the worst first, and the secure topics of every topic the user knows or those of one learning
    // goal (WeakAndSecure, #453).
    Task<WeakAndSecureTopics> WeakAndSecureAsync(Guid? learningGoalId, CancellationToken cancellationToken);

    Task<LearningStatistics> StatisticsAsync(CancellationToken cancellationToken);

    // How the user's topics stood at from and at to, and how many answers and card reviews haven't arrived.
    Task<MasteryChanges> ChangesAsync(
        IReadOnlyCollection<Guid> topicIds,
        DateTime from,
        DateTime to,
        IReadOnlyCollection<Guid> answerIds,
        ExpectedCardReviews cardReviews,
        CancellationToken cancellationToken);
}

// Introduced: the topic has an introduction, whichever session made it.
public sealed record TopicChange(Guid TopicId, TopicStanding? Before, TopicStanding? After, bool Introduced);

public sealed record MasteryChanges(IReadOnlyList<TopicChange> Topics, int MissingAnswers, int MissingCardReviews);

// What Flashcards has stored for these sessions, only a number since "again" repeats without end.
public sealed record ExpectedCardReviews(IReadOnlyCollection<Guid> SessionIds, int Count);

// LastAnswerId: the answer of the newest learning record of the topic, counted or not, null without any.
public sealed record TopicMastery(Guid TopicId, int Mastery, TopicState State, Guid? LastAnswerId = null);

public sealed record DecayedTopicMastery(Guid TopicId, DecayedTopic Standing);