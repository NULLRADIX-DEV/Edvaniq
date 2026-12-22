namespace Edvaniq.Client.Core;

// Two or three questions for a new topic from Assessment, through the web host (#355). Each is an attempt answered
// through IQuiz like any other.
public interface ICheckQuestions
{
    // With a session every call brings the same questions (#1164), without one new ones.
    Task<CallOutcome<CheckQuestions>> StartAsync(Guid topicId, Guid? sessionId, CancellationToken cancellationToken = default);

    // Only what the session already has. Null without any or when asking failed.
    Task<CheckQuestions?> StartedAsync(Guid topicId, Guid sessionId, CancellationToken cancellationToken = default);
}

// Questions has up to three when Ready, none otherwise.
public sealed record CheckQuestions(Guid TopicId, bool Ready, IReadOnlyList<CheckQuestion> Questions);

// Answered: the user gave an answer already, Correct is how it was graded.
public sealed record CheckQuestion(AskedQuestion Asked, bool Answered = false, bool? Correct = null);