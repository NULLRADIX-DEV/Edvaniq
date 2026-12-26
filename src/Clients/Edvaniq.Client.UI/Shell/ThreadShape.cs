namespace Edvaniq.Client.UI.Shell;

// What the drawing next to a page turns into. The page says the same as text.
public sealed record ThreadShape(ThreadKind Kind)
{
    public IReadOnlyList<ThreadStep> Steps { get; init; } = [];

    public int Percent { get; init; }

    public bool Picked { get; init; }

    public bool Equals(ThreadShape? other) =>
        other is not null && Kind == other.Kind && Percent == other.Percent && Picked == other.Picked && Steps.SequenceEqual(other.Steps);

    public override int GetHashCode() => HashCode.Combine(Kind, Percent, Picked, Steps.Count);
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
}

public enum ThreadStep
{
    Open,
    Next,
    Done,
}
