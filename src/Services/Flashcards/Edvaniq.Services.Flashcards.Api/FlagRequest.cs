using Edvaniq.Services.Flashcards.Domain;

namespace Edvaniq.Services.Flashcards.Api;

// The whole body is optional, and so is the reason in it
internal sealed record FlagRequest(string? Reason)
{
    public const string ReasonInvalid = "Wähle falsch oder unangemessen.";

    // By name only, Enum.Parse would take numbers too
    public static bool TryGetReason(FlagRequest? request, out ReportReason? reason)
    {
        reason = request?.Reason switch
        {
            "wrong" => ReportReason.Wrong,
            "inappropriate" => ReportReason.Inappropriate,
            _ => null,
        };
        return reason is not null || request?.Reason is null;
    }

    public static IResult Invalid() =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["reason"] = [ReasonInvalid] });
}