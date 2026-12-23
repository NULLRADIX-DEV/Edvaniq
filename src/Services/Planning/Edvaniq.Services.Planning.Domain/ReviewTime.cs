namespace Edvaniq.Services.Planning.Domain;

// A goal has its review minutes once a day, whichever of its blocks takes them (#459)
public static class ReviewTime
{
    // reviewed: every session of the goal that day past its review, a block started again counts once
    public static int Left(int planned, IEnumerable<ReviewedBlock> reviewed)
    {
        ArgumentNullException.ThrowIfNull(reviewed);
        return Math.Max(0, planned - reviewed.GroupBy(block => block.BlockId).Sum(sessions => sessions.Max(session => session.Minutes)));
    }
}

public sealed record ReviewedBlock(Guid BlockId, int Minutes);