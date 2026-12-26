using Edvaniq.Client.Core;

namespace Edvaniq.Client.UI.Pages;

// Goes on the element around text from the AI, for programs. AiNote is the label people see.
public static class AiMark
{
    public const string Attribute = "data-ai-generated";

    public static IReadOnlyDictionary<string, object> Always { get; } = new Dictionary<string, object> { [Attribute] = "true" };

    // A card the user changed is still the AI's, like its label
    public static IReadOnlyDictionary<string, object>? Of(CardInfo card) => When(!card.IsOwn);

    public static IReadOnlyDictionary<string, object>? When(bool fromAi) => fromAi ? Always : null;
}