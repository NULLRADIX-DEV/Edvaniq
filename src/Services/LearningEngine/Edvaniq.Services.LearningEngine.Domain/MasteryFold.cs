namespace Edvaniq.Services.LearningEngine.Domain;

// Value right after a counted record, plus the last three question results for the error rate
public sealed record MasteryFold(double Value, DateTime At, bool? LastCorrect, bool? PreviousCorrect, bool? EarlierCorrect = null);