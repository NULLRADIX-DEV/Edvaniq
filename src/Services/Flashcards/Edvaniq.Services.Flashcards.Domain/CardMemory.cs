namespace Edvaniq.Services.Flashcards.Domain;

// What the algorithm remembers of a card between two reviews. Starting over means dropping it.
// Stability is the number of days until recall drops to 90 %, difficulty runs from 1 to 10.
public sealed record CardMemory(double Stability, double Difficulty, DateOnly LastReview);