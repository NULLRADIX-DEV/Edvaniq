using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Domain;

namespace Edvaniq.Services.Flashcards.Api;

internal static class CardEndpoints
{
    public const string TopicMissing = "Wähle ein Thema für die Karte.";
    public const string TopicHidden = "Das Thema ist ausgeblendet. Blende es zuerst ein.";
    public const string KnowledgeUnavailable = "Die Themen sind gerade nicht erreichbar. Versuch es gleich noch einmal.";

    public static IEndpointRouteBuilder MapCardEndpoints(this IEndpointRouteBuilder app)
    {
        // Someone else's card looks like one that doesn't exist.
        app.MapGet("/cards/{id:guid}", async (Guid id, ICards cards, CancellationToken cancellationToken) =>
            await cards.FindAsync(id, cancellationToken) is { } card
                ? Results.Ok(CardResponse.From(card))
                : Results.NotFound());

        app.MapPost("/cards", CreateAsync);

        // The reason stays in this service, the event has no field for one.
        app.MapPost("/cards/{id:guid}/flag", async (Guid id, FlagRequest? request, CardFlagging flagging, CancellationToken cancellationToken) =>
        {
            if (!FlagRequest.TryGetReason(request, out var reason))
            {
                return FlagRequest.Invalid();
            }

            return await flagging.FlagAsync(id, reason, cancellationToken) ? Results.NoContent() : Results.NotFound();
        });

        return app;
    }

    private static async Task<IResult> CreateAsync(NewCard request, ITopicSource topics, ICards cards, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.TopicId is not { } topicId || topicId == Guid.Empty)
        {
            topicId = Guid.Empty;
            errors["topicId"] = [TopicMissing];
        }

        if (CardText.Parse(request.Front, request.Back, request.BothDirections, errors) is not { } text)
        {
            return Results.ValidationProblem(errors);
        }

        TopicState? topic;
        try
        {
            topic = await topics.FindAsync(topicId, cancellationToken);
        }
        catch (TopicSourceUnavailableException)
        {
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: KnowledgeUnavailable);
        }

        // Someone else's topic looks like one that doesn't exist.
        if (topic is null)
        {
            return Results.NotFound();
        }

        var added = await cards.AddAsync(topic, text, cancellationToken);
        return added.Error switch
        {
            null => Results.Created($"/cards/{added.Cards[0].Id}", new NewCardsResponse([.. added.Cards.Select(CardResponse.From)])),
            AddCardError.TopicHidden => Results.Problem(
                statusCode: StatusCodes.Status409Conflict,
                detail: TopicHidden,
                extensions: new Dictionary<string, object?> { ["code"] = "topicHidden" }),
            _ => Results.NotFound(),
        };
    }
}

internal sealed record NewCard(Guid? TopicId, string? Front, string? Back, bool BothDirections = false);

internal sealed record NewCardsResponse(IReadOnlyList<CardResponse> Cards);

internal sealed record CardResponse(Guid Id, Guid TopicId, string Front, string Back, Guid? PairId, DateOnly? DueOn, int NextReviewNumber)
{
    public static CardResponse From(Card card) =>
        new(card.Id, card.TopicId, card.Front, card.Back, card.PairId, card.DueOn, card.NextReviewNumber);
}