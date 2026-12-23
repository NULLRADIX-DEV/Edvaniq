namespace Edvaniq.Services.Planning.Domain;

// #459: a goal has its review minutes once a day, whichever block takes them
public static class ReviewTime
{
    // a block started again has several sessions but counts once
    public static int Left(int planned, IEnumerable<ReviewedBlock> reviewed)
    {
        ArgumentNullException.ThrowIfNull(reviewed);
        return Math.Max(0, planned - reviewed.GroupBy(block => block.BlockId).Sum(sessions => sessions.Max(session => session.Minutes)));
    }
}

public sealed record ReviewedBlock(Guid BlockId, int Minutes);