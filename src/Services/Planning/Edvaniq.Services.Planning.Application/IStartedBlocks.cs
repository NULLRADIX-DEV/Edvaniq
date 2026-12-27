using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.Application;

// The blocks of the current user that a session was started on, running or ended (#407).
public interface IStartedBlocks
{
    // of all learning goals together, newest session first, without bonus reviews
    Task<IReadOnlyList<StartedBlock>> OnAsync(DateOnly studyDay, CancellationToken cancellationToken);

    // the goals with any session on a topic they still have
    Task<IReadOnlySet<Guid>> GoalsAsync(CancellationToken cancellationToken);
}