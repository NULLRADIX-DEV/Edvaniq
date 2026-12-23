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

        // Planning asks this for the plan, so keep the fields.
        app.MapGet("/cards/due", async (ICards cards, CancellationToken cancellationToken) =>
            new DueCardsResponse(await cards.CountDueAsync(cancellationToken)));

        app.MapPost("/cards", CreateAsync);
        app.MapPut("/cards/{id:guid}", EditAsync);

        // Both may be repeated, the history stays.
        app.MapPut("/cards/{id:guid}/suspended", (Guid id, ICards cards, CancellationToken cancellationToken) =>
            SetSuspendedAsync(id, true, cards, cancellationToken));
        app.MapDelete("/cards/{id:guid}/suspended", (Guid id, ICards cards, CancellationToken cancellationToken) =>
            SetSuspendedAsync(id, false, cards, cancellationToken));

        app.MapDelete("/cards/{id:guid}", async (Guid id, ICards cards, CancellationToken cancellationToken) =>
            await cards.DeleteAsync(id, cancellationToken) ? Results.NoContent() : Results.NotFound());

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
            return Unavailable();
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
            TopicError.Hidden => Hidden(),
            _ => Results.NotFound(),
        };
    }

    private static async Task<IResult> EditAsync(
        Guid id, ChangedCard request, ITopicSource topics, ICards cards, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.TopicId == Guid.Empty)
        {
            errors["topicId"] = [TopicMissing];
        }

        if (CardText.Parse(request.Front, request.Back, bothDirections: false, errors) is not { } text)
        {
            return Results.ValidationProblem(errors);
        }

        if (await cards.TopicOfAsync(id, cancellationToken) is not { } currentTopic)
        {
            return Results.NotFound();
        }

        // Only a new topic is asked for, so a paused card can still be corrected.
        TopicState? topic = null;
        if (request.TopicId is { } topicId && topicId != currentTopic)
        {
            try
            {
                topic = await topics.FindAsync(topicId, cancellationToken);
            }
            catch (TopicSourceUnavailableException)
            {
                return Unavailable();
            }

            if (topic is null)
            {
                return TopicNotFound();
            }
        }

        var edited = await cards.EditAsync(id, text, topic, cancellationToken);
        return edited switch
        {
            { Card: { } changed } => Results.Ok(CardResponse.From(changed)),
            { Error: TopicError.Hidden } => Hidden(),
            { Error: TopicError.NotFound } => TopicNotFound(),
            _ => Results.NotFound(),
        };
    }

    private static async Task<IResult> SetSuspendedAsync(Guid id, bool suspended, ICards cards, CancellationToken cancellationToken) =>
        await cards.SetSuspendedAsync(id, suspended, cancellationToken) is { } card
            ? Results.Ok(CardResponse.From(card))
            : Results.NotFound();

    private static IResult Unavailable() =>
        Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: KnowledgeUnavailable);

    private static IResult Hidden() => Results.Problem(
        statusCode: StatusCodes.Status409Conflict,
        detail: TopicHidden,
        extensions: new Dictionary<string, object?> { ["code"] = "topicHidden" });

    // The code tells it apart from a missing card.
    private static IResult TopicNotFound() => Results.Problem(
        statusCode: StatusCodes.Status404NotFound,
        extensions: new Dictionary<string, object?> { ["code"] = "topicNotFound" });
}

internal sealed record NewCard(Guid? TopicId, string? Front, string? Back, bool BothDirections = false);

internal sealed record ChangedCard(string? Front, string? Back, Guid? TopicId = null);

internal sealed record DueCardsResponse(IReadOnlyList<DueTopic> Topics);

internal sealed record NewCardsResponse(IReadOnlyList<CardResponse> Cards);

internal sealed record CardResponse(
    Guid Id, Guid TopicId, string Front, string Back, Guid? PairId, DateOnly? DueOn, int NextReviewNumber, bool Suspended,
    CardSourceResponse? Source)
{
    public static CardResponse From(Card card) =>
        new(card.Id, card.TopicId, card.Front, card.Back, card.PairId, card.DueOn, card.NextReviewNumber, card.Suspended,
            CardSourceResponse.Of(card));
}

// The same fields as the source of a question, null for a card the user wrote.
internal sealed record CardSourceResponse(Guid DocumentId, Guid SectionId, string Model, string PromptVersion)
{
    public static CardSourceResponse? Of(Card card) => card.Source is { } source
        ? new(source.DocumentId, source.SectionId, source.ModelId, source.PromptVersion)
        : null;
}