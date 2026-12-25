using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Edvaniq.Client.Core;

// The first message per field of a 400, under the name the client knows
internal static class FieldErrors
{
    public static async Task<(IReadOnlyDictionary<string, string> Fields, string? TraceId)> ReadAsync(
        HttpResponseMessage response, IReadOnlyCollection<string> names, CancellationToken cancellationToken)
    {
        if (!string.Equals(response.Content.Headers.ContentType?.MediaType, "application/problem+json", StringComparison.OrdinalIgnoreCase))
        {
            return (new Dictionary<string, string>(), null);
        }

        try
        {
            var problem = await response.Content.ReadFromJsonAsync(FieldJson.Default.FieldProblem, cancellationToken);
            var fields = new Dictionary<string, string>();
            foreach (var (key, texts) in problem?.Errors ?? [])
            {
                var name = names.FirstOrDefault(known => string.Equals(known, key, StringComparison.OrdinalIgnoreCase));
                if (name is not null && texts?.FirstOrDefault(text => !string.IsNullOrWhiteSpace(text)) is { } text)
                {
                    fields[name] = text;
                }
            }

            return (fields, ProblemTrace.Check(problem?.TraceId));
        }
        catch (JsonException)
        {
            return (new Dictionary<string, string>(), null);
        }
    }
}

internal sealed record FieldProblem(Dictionary<string, string[]?>? Errors = null, string? TraceId = null);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(FieldProblem))]
internal sealed partial class FieldJson : JsonSerializerContext;