using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Domain;

namespace Edvaniq.Services.Flashcards.Api;

internal static class CardEndpoints
{
    public static IEndpointRouteBuilder MapCardEndpoints(this IEndpointRouteBuilder app)
    {
        // Someone else's card looks like one that doesn't exist.
        app.MapGet("/cards/{id:guid}", async (Guid id, ICards cards, CancellationToken cancellationToken) =>
            await cards.FindAsync(id, cancellationToken) is { } card
                ? Results.Ok(CardResponse.From(card))
                : Results.NotFound());

        return app;
    }
}

internal sealed record CardResponse(Guid Id, Guid TopicId, string Front, string Back)
{
    public static CardResponse From(Card card) => new(card.Id, card.TopicId, card.Front, card.Back);
}