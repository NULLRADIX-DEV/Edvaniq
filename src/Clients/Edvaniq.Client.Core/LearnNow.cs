namespace Edvaniq.Client.Core;

// #409: where Jetzt lernen leads, also the next step after a session
public enum LearnNowKind
{
    None,
    Wizard,
    Block,
    Bonus,
}

// BlockId only with Block
public sealed record LearnNowStep(LearnNowKind Kind, Guid? BlockId = null)
{
    public static readonly LearnNowStep None = new(LearnNowKind.None);

    public static readonly LearnNowStep Wizard = new(LearnNowKind.Wizard);

    public static readonly LearnNowStep Bonus = new(LearnNowKind.Bonus);

    // No goal first, then the block Planning names, then a bonus review once the day is done
    public static LearnNowStep Of(TodayPlan plan, bool noGoal) => noGoal
        ? Wizard
        : plan.NextBlockId is { } blockId
            ? new(LearnNowKind.Block, blockId)
            : plan.DailyGoal == DailyGoal.Reached ? Bonus : None;

    // #405: after a session Planning names the next block, without one a bonus review
    public static LearnNowStep Of(SessionReport report) => report.Next is { } next
        ? new(LearnNowKind.Block, next.BlockId)
        : Bonus;
}