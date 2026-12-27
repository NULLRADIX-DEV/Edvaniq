using System.Text;

namespace Edvaniq.Provenance.UnitTests;

public class ExportOriginTests
{
    private static readonly DateTime Now = new(2026, 12, 27, 10, 15, 0, DateTimeKind.Utc);

    [Fact]
    public void Read_TakesOnlyWhatAnExportWrote()
    {
        var json = Encoding.UTF8.GetString(ExportOrigin.Of("flashcards", Now, [new ExportedFile("flashcards.json", "ab")], ["card.front"]).ToJson());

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
}