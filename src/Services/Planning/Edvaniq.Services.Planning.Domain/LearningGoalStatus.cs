namespace Edvaniq.Services.Planning.Domain;

public enum LearningGoalStatus
{
    Active,

    // The exam is over, the user ends the goal or sets a new date
    NeedsDecision,

    Completed,
}