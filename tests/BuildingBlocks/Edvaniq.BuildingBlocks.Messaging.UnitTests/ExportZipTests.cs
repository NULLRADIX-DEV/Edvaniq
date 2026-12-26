using System.IO.Compression;
using System.Text;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Infrastructure.Export;

namespace Edvaniq.BuildingBlocks.Messaging.UnitTests;

// #1420: herkunft.json says which files an export has and which fields the AI wrote.
public class ExportZipTests
{
    private static readonly ExportHeader Header = new("flashcards", "3f0c", new DateTime(2026, 12, 27, 10, 15, 0, DateTimeKind.Utc));

    [Fact]
    public void Origin_ComesLast_AndNamesEveryOtherFileWithItsHash()
    {
        using var zip = Written(["card.back", "card.front"], ("flashcards.json", "abc"), ("files/a.txt", ""));

        Assert.Equal(["flashcards.json", "files/a.txt", "herkunft.json"], zip.Entries.Select(entry => entry.FullName));
        var origin = Origin(zip);
        Assert.Equal(1, origin.GetProperty("version").GetInt32());
        Assert.Equal("Edvaniq", origin.GetProperty("system").GetString());
        Assert.Equal("flashcards", origin.GetProperty("service").GetString());
        Assert.Equal("2026-12-27T10:15:00Z", origin.GetProperty("createdAt").GetString());
        Assert.Equal(["card.back", "card.front"], origin.GetProperty("aiGeneratedFields").EnumerateArray().Select(field => field.GetString()));

        // The known SHA-256 of "abc" and of nothing
        Assert.Equal(
            [
                ("flashcards.json", "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"),
                ("files/a.txt", "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"),
            ],
            origin.GetProperty("files").EnumerateArray().Select(file => (file.GetProperty("name").GetString(), file.GetProperty("sha256").GetString())));
    }

    [Fact]
    public void Origin_HasNoAccountId()
    {
        using var zip = Written([], ("flashcards.json", "abc"));

        Assert.DoesNotContain(Header.UserId, Origin(zip).GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public void Read_TakesOnlyWhatAnExportWrote()
    {
        var json = Encoding.UTF8.GetString(ExportOrigin.Of(Header, [new ExportedFile("flashcards.json", "ab")], ["card.front"]).ToJson());

        Assert.Equal("flashcards", ExportOrigin.Read(Encoding.UTF8.GetBytes(json))?.Service);
        string[] others =
        [
            "", "null", "[]", "{}", json + " ", json.Replace("\n", "\r\n", StringComparison.Ordinal),
            json.Replace("\"version\": 1", "\"version\": 2", StringComparison.Ordinal),
            json.Replace("\"Edvaniq\"", "\"Other\"", StringComparison.Ordinal),
            json.Replace("\"version\": 1,", "\"version\": 1, \"sub\": \"alice\",", StringComparison.Ordinal),
        ];
        Assert.All(others, other => Assert.Null(ExportOrigin.Read(Encoding.UTF8.GetBytes(other))));
    }

    private static ZipArchive Written(string[] aiFields, params (string Name, string Text)[] files)
    {
        var output = new MemoryStream();
        var zip = new ExportZip(output, Header);
        foreach (var (name, text) in files)
        {
            zip.Add(name, target => target.Write(Encoding.UTF8.GetBytes(text)));
        }

        zip.Finish(aiFields);
        return new ZipArchive(output, ZipArchiveMode.Read);
    }

    private static JsonElement Origin(ZipArchive zip)
    {
        using var content = zip.GetEntry("herkunft.json")!.Open();
        return JsonDocument.Parse(content).RootElement;
    }
}