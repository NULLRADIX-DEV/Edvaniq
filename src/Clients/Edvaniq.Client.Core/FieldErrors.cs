using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Edvaniq.Client.Core;

// What a 400 says per field.
internal static class FieldErrors
{
    // The first message per known field, whatever the case of its name. The body can be read only once.
    public static async Task<(IReadOnlyDictionary<string, string> Fields, string? TraceId)> ReadAsync(
        HttpResponseMessage response, IReadOnlyList<string> known, CancellationToken cancellationToken)
    {
        if (!string.Equals(response.Content.Headers.ContentType?.MediaType, "application/problem+json", StringComparison.OrdinalIgnoreCase))
        {
            return (new Dictionary<string, string>(), null);
        }

        try
        {
            var problem = await response.Content.ReadFromJsonAsync(FieldErrorsJson.Default.FieldProblem, cancellationToken);
            var fields = new Dictionary<string, string>();
            foreach (var (key, texts) in problem?.Errors ?? [])
            {
                var name = known.FirstOrDefault(field => string.Equals(field, key, StringComparison.OrdinalIgnoreCase));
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

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(FieldProblem))]
internal sealed partial class FieldErrorsJson : JsonSerializerContext;