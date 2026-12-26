namespace Edvaniq.Services.Planning.Domain;

// study days from the topic's sessions, null when there is none
public sealed record TopicPast(DateOnly? LastReview, DateOnly? FirstLearned)
{
    public static TopicPast None { get; } = new(null, null);
}