namespace Edvaniq.Client.UI.Shell;

// What the drawing next to a page turns into. The page says the same as text.
public sealed record ThreadShape(ThreadKind Kind)
{
    public IReadOnlyList<ThreadStep> Steps { get; init; } = [];

    public int Percent { get; init; }

    // Points of a curve, each from 0 to 100, the dot stands at the current one
    public IReadOnlyList<int> Values { get; init; } = [];

    public int Current { get; init; }

    public ThreadTone Tone { get; init; }

    // Next to a list or a form the phone keeps more room for them
    public bool Small { get; init; } = Kind is ThreadKind.Curve or ThreadKind.Card or ThreadKind.Goal or ThreadKind.Key;

    public bool Picked { get; init; }

    public bool Equals(ThreadShape? other) =>
        other is not null && Kind == other.Kind && Percent == other.Percent && Picked == other.Picked
        && Current == other.Current && Small == other.Small && Tone == other.Tone && Steps.SequenceEqual(other.Steps) && Values.SequenceEqual(other.Values);

    public override int GetHashCode() => HashCode.Combine(Kind, Percent, Picked, Current, Tone, Steps.Count, Values.Count);
}

public enum ThreadKind
{
    Path,
    Reading,
    Search,
    Question,
    Right,
    Wrong,
    Ring,
    Curve,
    Card,
    Goal,
    Key,
    Tangle,
}

// The color of the field
public enum ThreadTone
{
    Clay,
    Sage,
    Ocher,
    Lilac,
    Sky,
}

public enum ThreadStep
{
    Open,
    Next,
    Done,
}
