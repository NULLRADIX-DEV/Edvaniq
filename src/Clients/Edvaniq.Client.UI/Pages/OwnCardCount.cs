using Edvaniq.Client.Core;

namespace Edvaniq.Client.UI.Pages;

// #1220: how many cards the user wrote hang on topics about to go
internal static class OwnCardCount
{
    // Null when nobody can tell, the cards then stay
    public static async Task<int?> OfAsync(Task<CallOutcome<IReadOnlyList<Guid>>> topics, Task<CallOutcome<IReadOnlyList<OwnCardsOfTopic>>> cards)
    {
        await Task.WhenAll(topics, cards);
        return (await topics).Value is { } going && (await cards).Value is { } own
            ? own.Where(topic => going.Contains(topic.TopicId)).Sum(topic => topic.OwnCards)
            : null;
    }
}