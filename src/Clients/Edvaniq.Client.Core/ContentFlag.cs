using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Edvaniq.Client.Core;

public enum ReportReason
{
    Wrong,
    Inappropriate,
}

// #475: the services take a report all the same way, on their own paths. Ok only means it got through.
internal static class ContentFlag
{
    public static Task<CallOutcome<bool>> SendAsync(HttpClient http, string path, ReportReason? reason, CancellationToken cancellationToken) =>
        HostCall.GuardAsync(
            async () =>
            {
                using var response = await http.PostAsync(path, JsonContent.Create(new FlagBody(NameOf(reason)), FlagJson.Default.FlagBody), cancellationToken);
                return response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => CallOutcome<bool>.SignedOut,
                    HttpStatusCode.NotFound => new CallOutcome<bool>(CallResult.NotFound),
                    HttpStatusCode.TooManyRequests => await LimitAnswer.ReadAsync<bool>(response, cancellationToken),
                    _ when response.IsSuccessStatusCode => CallOutcome<bool>.Ok(true),
                    _ => CallOutcome<bool>.Failed(await ProblemTrace.ReadAsync(response, cancellationToken)),
                };
            },
            cancellationToken);

    private static string? NameOf(ReportReason? reason) => reason switch
    {
        ReportReason.Wrong => "wrong",
        ReportReason.Inappropriate => "inappropriate",
        _ => null,
    };
}

internal sealed record FlagBody(string? Reason);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(FlagBody))]
internal sealed partial class FlagJson : JsonSerializerContext;