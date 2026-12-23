using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Domain;

namespace Edvaniq.Services.Flashcards.Api;

internal static class CardListEndpoints
{
    public const string TopicMissing = "Es fehlt das Thema der Karten.";
    public const string OriginUnknown = "Diese Art von Karten gibt es nicht.";
    public const string CursorInvalid = "Hier geht die Liste nicht weiter. Lade sie neu.";

    private const int PageSize = 50;

    public static IEndpointRouteBuilder MapCardListEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/cards/counts", async (ICardList cards, CancellationToken cancellationToken) =>
            new CardCountsResponse(await cards.CountAsync(cancellationToken)));

        // A foreign topic is as empty as an unknown one.
        app.MapGet("/cards", async (Guid? topicId, string? origin, string? cursor, ICardList cards, CancellationToken cancellationToken) =>
        {
            if (topicId is not { } topic || topic == Guid.Empty)
            {
                return Invalid("topicId", TopicMissing);
            }

            CardOrigin? only = null;
            if (origin is not null && (only = CardOrigins.Parse(origin)) is null)
            {
                return Invalid("origin", OriginUnknown);
            }

            CardPosition? after = null;
            if (cursor is not null)
            {
                if (!CardCursor.TryRead(cursor, out var position))
                {
                    return Invalid("cursor", CursorInvalid);
                }

                after = position;
            }

            var page = await cards.PageAsync(topic, only, after, PageSize, cancellationToken);
            return Results.Ok(new CardPageResponse(
                [.. page.Cards.Select(CardResponse.From)], page.Next is { } next ? CardCursor.Write(next) : null));
        });

        return app;
    }

    private static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}

internal static class CardOrigins
{
    public static string NameOf(CardOrigin origin) => origin switch
    {
        CardOrigin.Own => "own",
        CardOrigin.Generated => "generated",
        CardOrigin.Mistake => "mistake",
        _ => throw new ArgumentOutOfRangeException(nameof(origin), origin, "This origin has no name yet."),
    };

    public static CardOrigin? Parse(string name) => name switch
    {
        "own" => CardOrigin.Own,
        "generated" => CardOrigin.Generated,
        "mistake" => CardOrigin.Mistake,
        _ => null,
    };
}

internal sealed record CardCountsResponse(IReadOnlyList<TopicCards> Topics);

internal sealed record CardPageResponse(IReadOnlyList<CardResponse> Cards, string? NextCursor);