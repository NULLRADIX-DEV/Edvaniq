namespace Edvaniq.Client.Core;

// The user's demo learning goal in Content (#557)
public interface IDemo
{
    // NotFound without a demo.
    Task<CallOutcome<DemoInfo>> FindAsync(CancellationToken cancellationToken = default);

    // Names another goal when the user already has a demo. NotFound for a goal that is gone.
    Task<CallOutcome<DemoInfo>> CreateAsync(Guid learningGoalId, CancellationToken cancellationToken = default);
}

public sealed record DemoInfo(Guid LearningGoalId, bool HasMaterial);