using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.Assessment.Domain;

// The fixed questions of a block, the same on every call. Nobody checks the block id.
public sealed class BlockQuiz : IOwnedByUser
{
    private BlockQuiz(Guid id, string ownerId, Guid blockId, Guid topicId, DateTime createdAt)
    {
        Id = id;
        OwnerId = ownerId;
        BlockId = blockId;
        TopicId = topicId;
        CreatedAt = createdAt;
    }

    public Guid Id { get; private set; }

    public string OwnerId { get; private set; }

    public Guid BlockId { get; private set; }

    // A block has at most one of each.
    public BlockQuizKind Kind { get; private set; }

    // Empty for a review, each attempt names its own topic.
    public Guid TopicId { get; private set; }

    // UTC.
    public DateTime CreatedAt { get; private set; }

    // Whether the pool was too small when the quiz was made (#387): it repeats a question answered recently or has fewer
    // questions than asked for. Null for quizzes from before.
    public bool? PoolTooSmall { get; private set; }

    // UTC, only for a short test: the user ended it and gets no second one
    public DateTime? FinishedAt { get; private set; }

    public static BlockQuiz CreateReview(string ownerId, Guid blockId, DateTime createdAt) =>
        new(Guid.CreateVersion7(createdAt), ownerId, blockId, Guid.Empty, createdAt) { Kind = BlockQuizKind.Review };

    // The short test of a learning goal, the goal takes the place of the block
    public static BlockQuiz CreatePlacement(string ownerId, Guid learningGoalId, DateTime createdAt) =>
        new(Guid.CreateVersion7(createdAt), ownerId, learningGoalId, Guid.Empty, createdAt) { Kind = BlockQuizKind.Placement };

    public void Finish(DateTime finishedAt)
    {
        if (Kind != BlockQuizKind.Placement || FinishedAt is not null)
        {
            throw new InvalidOperationException("Only an open short test can be finished.");
        }

        FinishedAt = finishedAt;
    }

    public static BlockQuiz Create(string ownerId, Guid blockId, Guid topicId, DateTime createdAt, bool poolTooSmall = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(ownerId);
        return new BlockQuiz(Guid.CreateVersion7(createdAt), ownerId, blockId, topicId, createdAt) { PoolTooSmall = poolTooSmall };
    }
}

// Stored by name.
public enum BlockQuizKind
{
    Topic,
    Review,
    Placement,
}