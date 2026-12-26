using Edvaniq.Services.LearningEngine.Application;
using Edvaniq.Services.LearningEngine.Domain;

namespace Edvaniq.Services.LearningEngine.Api;

internal static class StatisticsEndpoints
{
    public static IEndpointRouteBuilder MapStatisticsEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/statistics", async (IMasteries masteries, CancellationToken cancellationToken) =>
        {
            var statistics = await masteries.StatisticsAsync(cancellationToken);
            return new StatisticsResponse(
                statistics.AnsweredQuestions, statistics.AccuracyPercent, Entries(statistics.Strongest), Entries(statistics.Weakest));
        });

        return app;
    }

    private static List<RankedTopicEntry> Entries(IEnumerable<RankedTopic> topics) =>
        [.. topics.Select(topic => new RankedTopicEntry(topic.TopicId, topic.Mastery, StateNames.Of(topic.State)))];
}

// AccuracyPercent is null without any answered question
internal sealed record StatisticsResponse(
    int AnsweredQuestions, int? AccuracyPercent, IReadOnlyList<RankedTopicEntry> Strongest, IReadOnlyList<RankedTopicEntry> Weakest);

internal sealed record RankedTopicEntry(Guid TopicId, int Mastery, string State);