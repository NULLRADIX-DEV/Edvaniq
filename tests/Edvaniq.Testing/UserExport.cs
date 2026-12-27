using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Application;

using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Testing;

// What the operator's export command gives out about a user, read back from the ZIP.
public sealed class UserExport
{
    private UserExport(Dictionary<string, byte[]> entries)
    {
        Origin = JsonDocument.Parse(entries["herkunft.json"]).RootElement;
        Json = Encoding.UTF8.GetString(entries[$"{Origin.GetProperty("service").GetString()}.json"]);
        Html = Encoding.UTF8.GetString(entries.Single(entry => entry.Key.EndsWith(".html", StringComparison.Ordinal)).Value);
        Hashes = new(entries.Where(entry => entry.Key != "herkunft.json").ToDictionary(entry => entry.Key, entry => Convert.ToHexStringLower(SHA256.HashData(entry.Value))), StringComparer.Ordinal);
        Files = entries.Where(entry => entry.Key.StartsWith("files/", StringComparison.Ordinal)).ToDictionary();
        Root = JsonDocument.Parse(Json).RootElement;
        Tables = Root.GetProperty("tables");
    }

    public string Json { get; }

    public string Html { get; }

    // By the path in the ZIP.
    public IReadOnlyDictionary<string, byte[]> Files { get; }

    // What herkunft.json says about the other files.
    public JsonElement Origin { get; }

    public SortedDictionary<string, string> NamedHashes => new(
        Origin.GetProperty("files").EnumerateArray().ToDictionary(file => file.GetProperty("name").GetString()!, file => file.GetProperty("sha256").GetString()!),
        StringComparer.Ordinal);

    // Of the files as they are in the ZIP.
    public SortedDictionary<string, string> Hashes { get; }

    public JsonElement Root { get; }

    public JsonElement Tables { get; }

    // By the name of the entity, to compare with OwnedRows.
    public SortedDictionary<string, int> Rows => new(
        Tables.EnumerateObject().ToDictionary(
            table => char.ToUpperInvariant(table.Name[0]) + table.Name[1..],
            table => table.Value.GetArrayLength()),
        StringComparer.Ordinal);

    // Whose rows are in it.
    public IReadOnlyList<string?> Owners =>
        [.. Tables.EnumerateObject()
            .SelectMany(table => table.Value.EnumerateArray())
            .Select(row => row.GetProperty("ownerId").GetString())
            .Distinct()];

    // The columns of a row the AI wrote, sorted
    public static IReadOnlyList<string?> AiFields(JsonElement row) =>
        row.TryGetProperty("aiGeneratedFields", out var fields) ? [.. fields.EnumerateArray().Select(field => field.GetString()).Order(StringComparer.Ordinal)] : [];

    public static UserExport Of(IServiceProvider services, string userId)
    {
        using var scope = services.CreateScope();
        using var output = new MemoryStream();
        scope.ServiceProvider.GetRequiredService<IUserDataExport>().Write(userId, output);
        return Read(output.ToArray());
    }

    public static UserExport Read(byte[] bytes)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        return new UserExport(zip.Entries.ToDictionary(entry => entry.FullName, entry =>
        {
            using var content = entry.Open();
            using var copy = new MemoryStream();
            content.CopyTo(copy);
            return copy.ToArray();
        }));
    }
}