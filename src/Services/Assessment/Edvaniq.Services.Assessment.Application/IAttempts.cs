using Edvaniq.Services.Assessment.Domain;

namespace Edvaniq.Services.Assessment.Application;

// Questions and attempts of the current user. The owner filter keeps everyone else's out.
public interface IAttempts
{
    // Whether the user has the topic, as TopicsChanged told this service, and hasn't hidden it (#389). Questions of a
    // hidden topic stay, so it asks them again once shown.
    Task<bool> AsksTopicAsync(Guid topicId, CancellationToken cancellationToken);

    Task<IReadOnlyList<Question>> QuestionsOfAsync(Guid topicId, CancellationToken cancellationToken);

    // When the user last answered each question of these topics, only the questions they answered.
    Task<IReadOnlyDictionary<Guid, DateTime>> LastAnsweredAsync(IReadOnlyCollection<Guid> topicIds, CancellationToken cancellationToken);

    Task<Question?> FindQuestionAsync(Guid id, CancellationToken cancellationToken);

    Task<Attempt?> FindAsync(Guid id, CancellationToken cancellationToken);

    // The answered attempts of the block's quiz and those asked in the sessions (#403), the oldest answer first. Someone
    // else's block or session gives none.
    Task<IReadOnlyList<Attempt>> AnsweredInAsync(Guid? blockId, IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken);

    // #456: deliverable questions of the goal with a wrong last answer, the newest first.
    Task<IReadOnlyList<Mistake>> MistakesAsync(Guid learningGoalId, int limit, CancellationToken cancellationToken);

    // In their order, flagged ones only if answered. Null when the session has none on the topic.
    Task<IReadOnlyList<(Attempt Attempt, Question Question)>?> ChecksOfAsync(Guid sessionId, Guid topicId, CancellationToken cancellationToken);

    // All or none. False when the session has a set on the topic already.
    Task<bool> TryAddChecksAsync(IReadOnlyList<Attempt> checks, CancellationToken cancellationToken);

    void Add(Attempt attempt);

    // False if another request answered the attempt first. Nothing of this one is stored then.
    Task<bool> SaveAsync(CancellationToken cancellationToken);
}

// AnswerId is the last wrong attempt, the answerId of its learning record.
public sealed record Mistake(Guid QuestionId, Guid TopicId, Guid AnswerId, DateTime AnsweredAt, bool SavedAsCard);