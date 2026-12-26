using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.Planning.Domain;

// a block of a day planned for good (#524), open or done, only ids and no names
public sealed class PlannedBlock : IOwnedByUser
{
    private PlannedBlock(
        Guid id, string ownerId, Guid learningGoalId, DateOnly studyDay, Guid topicId, BlockKind kind, int minutes, int position, BlockReasonKind? reason)
    {
        Id = id;
        OwnerId = ownerId;
        LearningGoalId = learningGoalId;
        StudyDay = studyDay;
        TopicId = topicId;
        Kind = kind;
        Minutes = minutes;
        Position = position;
        Reason = reason;
    }

    public Guid Id { get; private set; }

    public string OwnerId { get; private set; }

    public Guid LearningGoalId { get; private set; }

    public DateOnly StudyDay { get; private set; }

    public Guid TopicId { get; private set; }

    public BlockKind Kind { get; private set; }

    public int Minutes { get; private set; }

    public int Position { get; private set; }

    public BlockReasonKind? Reason { get; private set; }

    public KeptBlock Kept => new(Id, LearningGoalId, new Block(TopicId, Minutes, Kind), Reason);

    public static PlannedBlock Create(string ownerId, DateOnly studyDay, KeptBlock block, int position)
    {
        ArgumentException.ThrowIfNullOrEmpty(ownerId);
        ArgumentNullException.ThrowIfNull(block);
        return new PlannedBlock(
            block.Id, ownerId, block.LearningGoalId, studyDay, block.Block.TopicId, block.Block.Kind, block.Block.Minutes, position, block.Reason);
    }

    public void Update(KeptBlock block, int position)
    {
        ArgumentNullException.ThrowIfNull(block);
        Minutes = block.Block.Minutes;
        Reason = block.Reason;
        Position = position;
    }
}