using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Edvaniq.Client.Core;

public sealed class HttpDemo(HttpClient http) : IDemo
{
    public const string Path = "api/content/demo";

    public Task<CallOutcome<DemoInfo>> FindAsync(CancellationToken cancellationToken = default) =>
        CallAsync(() => http.GetAsync(Path, cancellationToken), cancellationToken);

    public Task<CallOutcome<DemoInfo>> CreateAsync(Guid learningGoalId, CancellationToken cancellationToken = default) =>
        CallAsync(() => http.PostAsJsonAsync(Path, new DemoRequest(learningGoalId), DemoJson.Default.DemoRequest, cancellationToken), cancellationToken);

    private static Task<CallOutcome<DemoInfo>> CallAsync(Func<Task<HttpResponseMessage>> call, CancellationToken cancellationToken) =>
        HostCall.GuardAsync(
            async () =>
            {
                using var response = await call();
                switch (response.StatusCode)
                {
                    case HttpStatusCode.Unauthorized:
                        return CallOutcome<DemoInfo>.SignedOut;
                    case HttpStatusCode.NotFound:
                        return new CallOutcome<DemoInfo>(CallResult.NotFound);
                    case HttpStatusCode.TooManyRequests:
                        return await LimitAnswer.ReadAsync<DemoInfo>(response, cancellationToken);
                    case HttpStatusCode.ServiceUnavailable:
                        // without a sentence it's the gateway, a connection problem
                        return await ProblemTitle.ReadAsync(response, cancellationToken) is { } sentence
                            ? new CallOutcome<DemoInfo>(CallResult.Limited, Messages: [sentence])
                            : CallOutcome<DemoInfo>.Failed();
                    case var _ when !response.IsSuccessStatusCode:
                        return CallOutcome<DemoInfo>.Failed(await ProblemTrace.ReadAsync(response, cancellationToken));
                }

                return await response.Content.ReadFromJsonAsync(DemoJson.Default.DemoBody, cancellationToken) is { } demo
                    ? CallOutcome<DemoInfo>.Ok(new DemoInfo(demo.LearningGoalId, demo.Documents.Count > 0))
                    : CallOutcome<DemoInfo>.Failed();
            },
            cancellationToken);
}

internal sealed record DemoRequest(Guid LearningGoalId);

internal sealed record DemoBody(Guid LearningGoalId, IReadOnlyList<JsonElement> Documents);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(DemoRequest))]
[JsonSerializable(typeof(DemoBody))]
internal sealed partial class DemoJson : JsonSerializerContext;