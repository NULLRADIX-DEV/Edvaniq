using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Edvaniq.BuildingBlocks.Infrastructure.Export;

internal sealed class JsonExportWriter : IExportWriter, IDisposable
{
    // Umlauts stay readable, this is a file and no web page.
    private static readonly JsonSerializerOptions Values = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    public const string AiGeneratedFields = "aiGeneratedFields";

    // The writer keeps everything in memory until it is flushed.
    private const int FlushAt = 64 * 1024;

    private readonly Stream output;
    private readonly Utf8JsonWriter json;
    private readonly SortedSet<string> aiFields = new(StringComparer.Ordinal);
    private string table = "";

    public JsonExportWriter(Stream output, ExportHeader header)
    {
        this.output = output;
        json = new Utf8JsonWriter(output, new JsonWriterOptions { Indented = true, Encoder = Values.Encoder });
        json.WriteStartObject();
        json.WriteString("service", header.Service);
        json.WriteString("userId", header.UserId);
        json.WriteString("exportedAt", header.CreatedAt);
        json.WriteStartObject("tables");
    }

    public static string NameOf(string name) => JsonNamingPolicy.CamelCase.ConvertName(name);

    // Every field with text of the AI so far, as table.field
    public IReadOnlyCollection<string> AiFields => aiFields;

    public void StartTable(ExportTable table)
    {
        this.table = NameOf(table.Name);
        json.WriteStartArray(this.table);
    }

    public void Row(IEnumerable<ExportValue> values)
    {
        var fromAi = new List<string>();
        json.WriteStartObject();
        foreach (var (name, value, aiGenerated) in values)
        {
            json.WritePropertyName(NameOf(name));
            JsonSerializer.Serialize(json, value, value?.GetType() ?? typeof(object), Values);
            if (aiGenerated)
            {
                fromAi.Add(NameOf(name));
            }
        }

        if (fromAi.Count > 0)
        {
            aiFields.UnionWith(fromAi.Select(field => $"{table}.{field}"));
            json.WritePropertyName(AiGeneratedFields);
            JsonSerializer.Serialize(json, fromAi, Values);
        }

        json.WriteEndObject();
        if (json.BytesPending > FlushAt)
        {
            json.Flush();
        }
    }

    public void EndTable() => json.WriteEndArray();

    public void Finish()
    {
        json.WriteEndObject();
        json.WriteEndObject();
    }

    public void Dispose()
    {
        json.Dispose();
        output.Dispose();
    }
}