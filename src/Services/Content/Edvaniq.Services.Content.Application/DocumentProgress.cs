using Edvaniq.Services.Content.Domain;

namespace Edvaniq.Services.Content.Application;

// #555: where a running document stands, Step is null once it is ready or failed
public sealed record DocumentProgress(string? Step, bool WaitsForAi)
{
    public const string Waiting = "waiting";
    public const string Topics = "topics";
    public const string Questions = "questions";

    public static DocumentProgress Of(DocumentStatus status, DateTime? analyzedAt, int aiOutages, DateTime? nextAttemptAt, DateTime now)
    {
        var step = status switch
        {
            DocumentStatus.Uploaded => Waiting,
            DocumentStatus.Analyzing => analyzedAt is null ? Topics : Questions,
            _ => null,
        };

        // Waiting for the quota counts no outage, and once the time is up the next attempt runs
        return new(step, step is not null && aiOutages > 0 && nextAttemptAt > now);
    }
}