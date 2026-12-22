using System.Text.Json;
using System.Text.Json.Serialization;

namespace Edvaniq.Client.Core;

// Markdown from the AI, only SafeMarkdown shows it. Anywhere else it reads as Misplaced.
[JsonConverter(typeof(MarkdownTextJson))]
public readonly record struct MarkdownText
{
    public const string Misplaced = "[Markdown ohne SafeMarkdown]";

    private readonly string? value;

    private MarkdownText(string? value) => this.value = value;

    // ClientMarkupTests allows this name only in SafeMarkdown
    public string RawMarkdown => value ?? "";

    public bool IsBlank => string.IsNullOrWhiteSpace(value);

    public static implicit operator MarkdownText(string? value) => new(value);

    public override string ToString() => Misplaced;
}

internal sealed class MarkdownTextJson : JsonConverter<MarkdownText>
{
    public override MarkdownText Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetString();

    public override void Write(Utf8JsonWriter writer, MarkdownText value, JsonSerializerOptions options) => writer.WriteStringValue(value.RawMarkdown);
}