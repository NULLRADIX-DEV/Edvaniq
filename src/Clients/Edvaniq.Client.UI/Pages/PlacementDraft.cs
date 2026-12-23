namespace Edvaniq.Client.UI.Pages;

// A choice of the short test not saved before the login ran out. ResponseTimeMs once it was sent.
public sealed record PlacementDraft(Guid QuestionId, IReadOnlyList<int> Chosen, int SpentMs, int? ResponseTimeMs);