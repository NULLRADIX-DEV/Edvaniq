using System.Text.Json;

namespace Edvaniq.Provenance;

// Last entry of the ZIP. No account id, it gets passed around for the signature.
public sealed record ExportOrigin(
    int Version, string System, string Service, DateTime CreatedAt, IReadOnlyList<ExportedFile> Files, IReadOnlyList<string> AiGeneratedFields)
{
    public const string FileName = "herkunft.json";
    public const int MaxBytes = 4 * 1024 * 1024;
    public const int CurrentVersion = 1;
    public const string SystemName = "Edvaniq";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true, NewLine = "\n" };

    public static ExportOrigin Of(string service, DateTime createdAt, IReadOnlyList<ExportedFile> files, IEnumerable<string> aiGeneratedFields) =>
        new(CurrentVersion, SystemName, service, createdAt, files, [.. aiGeneratedFields]);

    public byte[] ToJson() => JsonSerializer.SerializeToUtf8Bytes(this, Options);

    // Only what ToJson wrote, byte for byte. Anything else gives null.
    public static ExportOrigin? Read(ReadOnlySpan<byte> json)
    {
        try
        {
            var origin = JsonSerializer.Deserialize<ExportOrigin>(json, Options);
            return origin is { Version: CurrentVersion, System: SystemName, Files.Count: > 0 } && json.SequenceEqual(origin.ToJson()) ? origin : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

// Sha256 is lower case hex, like sha256sum prints it.
public sealed record ExportedFile(string Name, string Sha256);