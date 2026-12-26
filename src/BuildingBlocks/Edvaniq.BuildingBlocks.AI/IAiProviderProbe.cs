namespace Edvaniq.BuildingBlocks.AI;

// Costs nothing, no model is asked. Only a real provider has one
public interface IAiProviderProbe
{
    Task<AiProviderState> AskAsync(CancellationToken cancellationToken);
}

public enum AiProviderState
{
    // Nobody asked yet, or the provider has no such question
    Unknown,

    Reachable,

    Unreachable,

    // It turns our key away, so the fault is ours
    Refused,
}