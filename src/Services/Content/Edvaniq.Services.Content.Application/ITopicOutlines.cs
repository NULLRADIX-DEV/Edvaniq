using Edvaniq.Services.Content.Domain;

namespace Edvaniq.Services.Content.Application;

// The current user's topic outlines, the owner comes from the token.
public interface ITopicOutlines
{
    Task<TopicOutline?> FindAsync(Guid id, CancellationToken cancellationToken);

    // A new outline for the worker, or the user's pending one. The caller checked the goal is the user's.
    Task<TopicOutline> RequestAsync(Guid learningGoalId, string subject, string? goal, int weeks, CancellationToken cancellationToken);
}