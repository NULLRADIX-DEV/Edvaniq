using System.Text;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Infrastructure.Export;

namespace Edvaniq.BuildingBlocks.Messaging.UnitTests;

// #573: both files of an export show the same rows, one for people and one for machines.
public class ExportWriterTests
{
    private const string Hostile = "<script>alert('x')</script><img src=x onerror=\"alert(1)\">";

    private static readonly DateTime Now = new(2026, 12, 23, 10, 15, 0, DateTimeKind.Utc);

    private static readonly ExportHeader Header = new("flashcards", "3f0c", Now);

    [Fact]
    public void Html_NamesServiceTimeAndAccount_AndEveryTable()
    {
        var html = Html([new("Front", "Was?"), new("CreatedAt", Now), new("Suspended", true)]);

        Assert.Contains("<th>Dienst</th><td>flashcards</td>", html, StringComparison.Ordinal);
        Assert.Contains("<th>Zeitpunkt des Exports</th><td>2026-12-23 10:15:00 UTC</td>", html, StringComparison.Ordinal);
        Assert.Contains("<th>Konto-ID</th><td>3f0c</td>", html, StringComparison.Ordinal);
        Assert.Contains("<h2>Karteikarten</h2>", html, StringComparison.Ordinal);
        Assert.Contains("<th>front</th><td>Was?</td>", html, StringComparison.Ordinal);
        Assert.Contains("<th>createdAt</th><td>2026-12-23 10:15:00 UTC</td>", html, StringComparison.Ordinal);
        Assert.Contains("<th>suspended</th><td>ja</td>", html, StringComparison.Ordinal);
    }

    // Text of users and of the AI, in a value, in a list and as the title of a file.
    [Fact]
    public void Html_ShowsMarkupAsText_AndAllowsNoScript()
    {
        var html = Html([new("Front", Hostile), new("Options", new[] { Hostile })], new ExportFile("a.pdf", Hostile, () => null));

        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img", html, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3, html.Split("&lt;script&gt;alert(&#39;x&#39;)&lt;/script&gt;").Length - 1);
        Assert.Contains("content=\"default-src 'none'; style-src 'unsafe-inline'\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Html_SaysWhenATableIsEmpty() => Assert.Contains("<p>Keine Einträge.</p>", Html(null), StringComparison.Ordinal);

    [Fact]
    public void Json_KeepsTypesAndText()
    {
        using var output = new MemoryStream();
        using (var writer = new JsonExportWriter(output, Header))
        {
            writer.StartTable(Table);
            writer.Row([new("Front", $"Grüße {Hostile}"), new("Options", new[] { 1, 2 }), new("Kind", DayOfWeek.Monday), new("SentAt", null)]);
            writer.EndTable();
            writer.Finish();
        }

        var root = JsonDocument.Parse(output.ToArray()).RootElement;
        Assert.Equal("flashcards", root.GetProperty("service").GetString());
        Assert.Equal(Now, root.GetProperty("exportedAt").GetDateTime());
        var row = root.GetProperty("tables").GetProperty("card")[0];
        Assert.Equal($"Grüße {Hostile}", row.GetProperty("front").GetString());
        Assert.Equal(2, row.GetProperty("options").GetArrayLength());
        Assert.Equal("Monday", row.GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("sentAt").ValueKind);
        Assert.Contains("Grüße", Encoding.UTF8.GetString(output.ToArray()), StringComparison.Ordinal);
    }

    [Fact]
    public void TextOfTheAi_IsMarkedInBothFiles()
    {
        ExportValue[] row = [new("Front", "Was?", AiGenerated: true), new("ModelId", "simulated"), new("Options", new[] { "a" }, AiGenerated: true)];

        Assert.Contains("<th>front</th><td data-ai-generated=\"true\">Was?</td>", Html(row), StringComparison.Ordinal);
        Assert.Contains("<th>modelId</th><td>simulated</td>", Html(row), StringComparison.Ordinal);
        Assert.Equal(["front", "options"], Json(row).GetProperty("aiGeneratedFields").EnumerateArray().Select(field => field.GetString()));
        Assert.False(Json([new("Front", "Was?")]).TryGetProperty("aiGeneratedFields", out _));
    }

    [Fact]
    public void FieldsOfTheAi_AreCollectedOverAllRows()
    {
        using var writer = new JsonExportWriter(new MemoryStream(), Header);
        writer.StartTable(Table);
        writer.Row([new("Id", 1), new("Front", "Was?", AiGenerated: true)]);
        writer.Row([new("Front", "Wer?", AiGenerated: true), new("Back", "Ich", AiGenerated: true)]);
        writer.EndTable();
        writer.Finish();

        Assert.Equal(["card.back", "card.front"], writer.AiFields);
    }

    private static ExportTable Table => new(typeof(Card), "Karteikarten");

    private static string Html(ExportValue[]? row, params ExportFile[] files)
    {
        using var output = new MemoryStream();
        using (var writer = new HtmlExportWriter(output, Header))
        {
            writer.StartTable(Table);
            if (row is not null)
            {
                writer.Row(row);
            }

            writer.EndTable();
            writer.Finish(files);
        }

        return Encoding.UTF8.GetString(output.ToArray());
    }

    private static JsonElement Json(ExportValue[] row)
    {
        using var output = new MemoryStream();
        using (var writer = new JsonExportWriter(output, Header))
        {
            writer.StartTable(Table);
            writer.Row(row);
            writer.EndTable();
            writer.Finish();
        }

        return JsonDocument.Parse(output.ToArray()).RootElement.GetProperty("tables").GetProperty("card")[0];
    }

    private sealed class Card;
}