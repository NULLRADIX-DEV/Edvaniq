using Edvaniq.Client.Core;

namespace Edvaniq.Client.UI.Pages;

// A question left open when the login ran out, SpentMs until then, ResponseTimeMs once it was sent
public sealed record QuestionDraft(AskedQuestion Asked, int SpentMs, int? Selected, int? ResponseTimeMs, IReadOnlyList<int> Ticked)
{
    public bool HasChoice => Selected is not null || Ticked.Count > 0;
}