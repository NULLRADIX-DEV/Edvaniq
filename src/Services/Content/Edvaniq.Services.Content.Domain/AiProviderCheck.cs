namespace Edvaniq.Services.Content.Domain;

// What the worker last heard about the AI provider, one row at most
public sealed class AiProviderCheck
{
    public const int TheOne = 1;

    // Three missed rounds, then the worker is the problem and the row says nothing
    public static readonly TimeSpan GoodFor = TimeSpan.FromMinutes(15);

    private AiProviderCheck(DateTime since)
    {
        Since = since;
        CheckedAt = since;
    }

    public int Id { get; private set; } = TheOne;

    public AiProviderHealth State { get; private set; }

    // UTC, like the other times
    public DateTime Since { get; private set; }

    public DateTime CheckedAt { get; private set; }

    // The first failed round, one alone doesn't make an outage
    public DateTime? FailingSince { get; private set; }

    public static AiProviderCheck Start(DateTime now) => new(now);

    public bool IsFresh(DateTime now) => now - CheckedAt <= GoodFor;

    // Returns the state before
    public AiProviderHealth Record(AiProviderHealth heard, DateTime now)
    {
        var before = State;
        CheckedAt = now;
        if (heard != AiProviderHealth.Unreachable)
        {
            FailingSince = null;
            Change(heard, now);
        }
        else if (FailingSince is { } first)
        {
            Change(heard, first);
        }
        else
        {
            FailingSince = now;
        }

        return before;
    }

    private void Change(AiProviderHealth state, DateTime since)
    {
        if (State != state)
        {
            State = state;
            Since = since;
        }
    }
}

public enum AiProviderHealth
{
    Unknown,

    Reachable,

    Unreachable,

    // Our key is turned away
    Refused,
}