namespace Edvaniq.Services.Flashcards.Domain;

// Stored by name.
public enum CardOrigin
{
    Own,
    Generated,

    // From a question the user answered wrong.
    Mistake,
}