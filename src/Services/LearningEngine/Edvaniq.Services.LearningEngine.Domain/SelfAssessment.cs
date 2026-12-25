using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.LearningEngine.Domain;

// How the user rated a topic before the first answer, 1 never heard of it to 5 knows it well
public sealed class SelfAssessment : IOwnedByUser
{
    public const int Lowest = 1;

    public const int Highest = 5;

    private SelfAssessment(string ownerId, Guid topicId, int rating, DateTime assessedAt)
    {
        OwnerId = ownerId;
        TopicId = topicId;
        Rating = rating;
        AssessedAt = assessedAt;
    }

    public string OwnerId { get; private set; }

    public Guid TopicId { get; private set; }

    public int Rating { get; private set; }

    public DateTime AssessedAt { get; private set; }

    public static bool IsRating(int rating) => rating is >= Lowest and <= Highest;

    public static SelfAssessment Create(string ownerId, Guid topicId, int rating, DateTime assessedAt) =>
        new(ownerId, topicId, Checked(rating), assessedAt);

    public void Change(int rating, DateTime assessedAt)
    {
        if (Checked(rating) == Rating)
        {
            return;
        }

        (Rating, AssessedAt) = (rating, assessedAt);
    }

    private static int Checked(int rating) =>
        IsRating(rating) ? rating : throw new ArgumentOutOfRangeException(nameof(rating), rating, "A rating goes from 1 to 5.");
}