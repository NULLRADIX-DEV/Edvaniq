namespace Edvaniq.Services.Content.Application;

// The user deleted the goal meanwhile, callers answer like for an unknown one
public sealed class LearningGoalDeletedException() : Exception("The learning goal is deleted.");