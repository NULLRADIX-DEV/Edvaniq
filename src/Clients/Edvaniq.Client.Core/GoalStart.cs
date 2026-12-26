namespace Edvaniq.Client.Core;

// #558: what the services say about a new goal, a service without an answer leaves its part empty
public sealed record GoalStartState
{
    // Completed, or its exam is over
    public bool Closed { get; init; }

    public bool HasSessions { get; init; }

    public bool HasMaterial { get; init; }

    public bool Analyzing { get; init; }

    public int Topics { get; init; }

    // Open for a rating and without one
    public int Unrated { get; init; }

    // Some are rated or skipped, leaving out the others was a choice
    public bool AssessmentSeen { get; init; }

    public bool PlacementOffered { get; init; }

    public bool PlacementSeen { get; init; }

    // Today's first open block of this goal
    public Guid? BlockId { get; init; }
}

public enum GoalStartStep
{
    Closed,

    // The first session was there, the goal goes on as usual
    Over,

    Material,
    Assessment,
    Placement,
    Analysis,

    // Everything is ready, but today's plan has no block for the goal
    NotToday,

    Session,
}

// The way to the first session. Never stored: every visit reads it off the state anew.
public static class GoalStart
{
    // A block always wins, the voluntary steps never hold up the session
    public static GoalStartStep StepOf(GoalStartState state) => state switch
    {
        { Closed: true } => GoalStartStep.Closed,
        { HasSessions: true } => GoalStartStep.Over,
        { BlockId: not null } => GoalStartStep.Session,
        { HasMaterial: false } => GoalStartStep.Material,
        { Unrated: > 0, AssessmentSeen: false } => GoalStartStep.Assessment,
        { PlacementOffered: true, PlacementSeen: false } => GoalStartStep.Placement,
        { Analyzing: true } => GoalStartStep.Analysis,
        // Material without a single topic failed or taught nothing, the user needs another one
        { Topics: 0 } => GoalStartStep.Material,
        _ => GoalStartStep.NotToday,
    };

    public static Guid? BlockOf(TodayPlan plan, Guid goalId) =>
        plan.Blocks.FirstOrDefault(block => block is { Done: false, Id: not null } && block.LearningGoalId == goalId)?.Id;
}