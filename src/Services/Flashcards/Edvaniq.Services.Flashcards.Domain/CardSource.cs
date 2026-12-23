namespace Edvaniq.Services.Flashcards.Domain;

public sealed record CardSource(Guid DocumentId, Guid SectionId, string ModelId, string PromptVersion);