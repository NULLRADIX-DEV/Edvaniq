using Edvaniq.Services.Flashcards.Domain;

namespace Edvaniq.Services.Flashcards.Application;

// What the user typed for a card, checked and trimmed.
public sealed record CardText(string Front, string Back, bool BothDirections)
{
    public const string FrontMissing = "Die Frage ist leer. Schreib eine Frage auf die Karte.";
    public const string BackMissing = "Die Antwort ist leer. Schreib eine Antwort auf die Karte.";
    public const string FrontTooLong = "Die Frage ist zu lang. Erlaubt sind höchstens 500 Zeichen.";
    public const string BackTooLong = "Die Antwort ist zu lang. Erlaubt sind höchstens 1000 Zeichen.";
    public const string BackTooLongForBoth = "Die Antwort ist zu lang für beide Richtungen. Erlaubt sind dann höchstens 500 Zeichen.";

    // Null with an error per field if something is wrong.
    public static CardText? Parse(string? front, string? back, bool bothDirections, IDictionary<string, string[]> errors)
    {
        var (question, answer) = (front?.Trim() ?? "", back?.Trim() ?? "");
        if (CheckFront(question) is { } frontError)
        {
            errors["front"] = [frontError];
        }

        if (CheckBack(answer, bothDirections) is { } backError)
        {
            errors["back"] = [backError];
        }

        return errors.Count == 0 ? new CardText(question, answer, bothDirections) : null;
    }

    private static string? CheckFront(string front) => front.Length switch
    {
        0 => FrontMissing,
        > Card.FrontMaxLength => FrontTooLong,
        _ => null,
    };

    // With both directions the answer is the question of the second card.
    private static string? CheckBack(string back, bool bothDirections) => back.Length switch
    {
        0 => BackMissing,
        > Card.BackMaxLength => BackTooLong,
        > Card.FrontMaxLength when bothDirections => BackTooLongForBoth,
        _ => null,
    };
}