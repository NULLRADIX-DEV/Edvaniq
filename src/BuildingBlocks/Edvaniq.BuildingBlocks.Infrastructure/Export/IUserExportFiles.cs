namespace Edvaniq.BuildingBlocks.Infrastructure.Export;

// The uploads of a user, for a service that keeps any.
public interface IUserExportFiles
{
    IReadOnlyList<ExportFile> Of(string userId);
}

// Name is only the file name, never what the user called it. Open gives null if the bytes are gone.
public sealed record ExportFile(string Name, string Title, Func<Stream?> Open);