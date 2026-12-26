using System.Text.Json;

namespace Edvaniq.BuildingBlocks.Infrastructure.Export;

// Last entry of the ZIP. No account id, it gets passed around for the signature.
public sealed record ExportOrigin(
    int Version, string System, string Service, DateTime CreatedAt, IReadOnlyList<ExportedFile> Files, IReadOnlyList<string> AiGeneratedFields)
{
    public const string FileName = "herkunft.json";
    public const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    internal static ExportOrigin Of(ExportHeader header, IReadOnlyList<ExportedFile> files, IEnumerable<string> aiGeneratedFields) =>
        new(CurrentVersion, "Edvaniq", header.Service, header.CreatedAt, files, [.. aiGeneratedFields]);

    public byte[] ToJson() => JsonSerializer.SerializeToUtf8Bytes(this, Options);
}

// Sha256 is lower case hex, like sha256sum prints it.
public sealed record ExportedFile(string Name, string Sha256);