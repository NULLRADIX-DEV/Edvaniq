using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.Planning.Domain;

// A learning goal the user deleted, Content and Knowledge ask for it
public sealed class DeletedLearningGoal : IOwnedByUser
{
    public static readonly TimeSpan OverdueAfter = TimeSpan.FromHours(24);

    private DeletedLearningGoal(string ownerId, Guid learningGoalId, DateTime deletedAt, bool deleteOwnCards)
    {
        OwnerId = ownerId;
        LearningGoalId = learningGoalId;
        DeletedAt = deletedAt;
        DeleteOwnCards = deleteOwnCards;
    }

    public Guid LearningGoalId { get; private set; }

    public string OwnerId { get; private set; }

    // UTC, taken before the commit.
    public DateTime DeletedAt { get; private set; }

    // The user wants the cards they wrote gone too.
    public bool DeleteOwnCards { get; private set; }

    // UTC, when Content had looked a second time and found nothing left.
    public DateTime? ContentConfirmedAt { get; private set; }

    public DateTime? KnowledgeConfirmedAt { get; private set; }

    // Without a choice the cards stay.
    public static DeletedLearningGoal Of(string ownerId, Guid learningGoalId, DateTime deletedAt, bool? deleteOwnCards = null) =>
        new(ownerId, learningGoalId, deletedAt, deleteOwnCards ?? false);

    public DateTime? ConfirmedAt(GoalDataService service) => service switch
    {
        GoalDataService.Content => ContentConfirmedAt,
        GoalDataService.Knowledge => KnowledgeConfirmedAt,
        _ => throw new ArgumentOutOfRangeException(nameof(service), service, null),
    };

    // The first confirmation counts, another one changes nothing.
    public void Confirm(GoalDataService service, DateTime now)
    {
        switch (service)
        {
            case GoalDataService.Content:
                ContentConfirmedAt ??= now;
                break;
            case GoalDataService.Knowledge:
                KnowledgeConfirmedAt ??= now;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(service), service, null);
        }
    }
}