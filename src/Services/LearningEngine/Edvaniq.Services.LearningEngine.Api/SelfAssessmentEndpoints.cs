using System.Text.Json;

using Edvaniq.Services.LearningEngine.Application;
using Edvaniq.Services.LearningEngine.Domain;

namespace Edvaniq.Services.LearningEngine.Api;

// The user's own rating of their topics, it sets where the mastery starts
internal static class SelfAssessmentEndpoints
{
    private const int MaxTopics = 100;

    public static IEndpointRouteBuilder MapSelfAssessmentEndpoints(this IEndpointRouteBuilder app)
    {
        var assessments = app.MapGroup("/self-assessments");

        assessments.MapGet("/", async (string? learningGoalId, ISelfAssessments topics, CancellationToken cancellationToken) =>
        {
            Guid? goal = null;
            if (learningGoalId is not null)
            {
                if (!Guid.TryParse(learningGoalId, out var parsed))
                {
                    return Invalid("learningGoalId", "Must be a GUID.");
                }

                goal = parsed;
            }

            return Results.Ok(new SelfAssessmentsResponse(await topics.ListAsync(goal, cancellationToken)));
        });

        // Topics not named keep their rating, the same call twice changes nothing
        assessments.MapPut("/", async (SelfAssessmentsRequest request, ISelfAssessments topics, CancellationToken cancellationToken) =>
        {
            if (request.Ratings is not { Count: > 0 and <= MaxTopics } entries)
            {
                return Invalid("ratings", $"Between 1 and {MaxTopics} topics.");
            }

            var ratings = new Dictionary<Guid, int>();
            for (var i = 0; i < entries.Count; i++)
            {
                if (Text(entries[i]?.TopicId) is not { } text || !Guid.TryParse(text, out var topicId))
                {
                    return Invalid($"ratings[{i}].topicId", "Must be a GUID.");
                }

                if (Number(entries[i]?.Rating) is not { } rating || !SelfAssessment.IsRating(rating))
                {
                    return Invalid($"ratings[{i}].rating", $"Must be a whole number from {SelfAssessment.Lowest} to {SelfAssessment.Highest}.");
                }

                if (!ratings.TryAdd(topicId, rating))
                {
                    return Invalid($"ratings[{i}].topicId", "Is named twice.");
                }
            }

            var saved = await topics.SaveAsync(ratings, cancellationToken);
            return Results.Ok(new SelfAssessmentsSavedResponse(saved.Topics, saved.UnknownTopicIds));
        });

        return app;
    }

    private static IResult Invalid(string field, string error) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [error] });

    private static string? Text(JsonElement? value) =>
        value is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;

    private static int? Number(JsonElement? value) =>
        value is { ValueKind: JsonValueKind.Number } number && number.TryGetInt32(out var whole) ? whole : null;
}

internal sealed record SelfAssessmentsRequest(IReadOnlyList<RatingEntry?>? Ratings);

// Raw JSON, a wrong value gets a message at its entry
internal sealed record RatingEntry(JsonElement? TopicId, JsonElement? Rating);

internal sealed record SelfAssessmentsResponse(IReadOnlyList<AssessedTopic> Topics);

internal sealed record SelfAssessmentsSavedResponse(IReadOnlyList<AssessedTopic> Topics, IReadOnlyList<Guid> UnknownTopicIds);