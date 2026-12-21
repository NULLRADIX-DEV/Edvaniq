namespace Edvaniq.Services.Content.Application;

// #530: the goal holds this material already, as the user's document Existing.
public sealed class DuplicateMaterialException(Guid existing) : Exception("The learning goal holds this material already.")
{
    public const string Code = "duplicate_material";

    public const string Title = "Dieses Material hast du in diesem Lernziel schon.";

    public Guid Existing { get; } = existing;
}