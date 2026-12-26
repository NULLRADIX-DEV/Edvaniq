using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Domain;

using Microsoft.AspNetCore.Mvc;

namespace Edvaniq.Services.Flashcards.Api;

internal static class CardEndpoints
{
    public const string TopicMissing = "Wähle ein Thema für die Karte.";
    public const string CardsTopicMissing = "Wähle ein Thema für die Karten.";
    public const string TopicHidden = "Das Thema ist ausgeblendet. Blende es zuerst ein.";
    public static readonly string MinutesInvalid = $"Gib zwischen 1 und {DailyCards.MaxMinutes} Minuten an.";
    public static readonly string LimitInvalid = $"Gib zwischen 1 und {DailyCards.MaxLimit} Karten an.";
    public static readonly string TooManyTopics = $"Gib höchstens {DailyCards.MaxTopics} Themen an.";

    public static readonly string TooManySessions = $"Gib höchstens {DailyCards.MaxSessions} Sessions an.";
    public const string SessionMissing = "Gib mindestens eine Session an.";
    public const string KnowledgeUnavailable = "Die Themen sind gerade nicht erreichbar. Versuch es gleich noch einmal.";

    public const string AnswerMissing = "Es fehlt die Antwort, aus der die Karte entstehen soll.";
    public const string AnswerNotWrong = "Als Karte speichern geht nur bei falsch beantworteten Fragen.";
    public const string QuestionFlagged = "Du hast diese Frage gemeldet. Sie lässt sich nicht als Karte speichern.";
    public const string CardFlagged = "Du hast diese Karte gemeldet. Wir prüfen sie noch.";
    public const string CardRemoved = "Diese Karte wurde nach deiner Meldung entfernt. Sie lässt sich nicht neu anlegen.";
    public const string QuestionTooLong = "Diese Frage ist zu lang für eine Karte.";
    public const string AssessmentUnavailable = "Die Frage ist gerade nicht erreichbar. Versuch es gleich noch einmal.";
    public const string ExplanationTooLong = "Die Erklärung ist zu lang. Erlaubt sind höchstens 4000 Zeichen.";

    // Enough for one page, the count names all.
    private const int WithoutTopicLimit = 200;

    public static IEndpointRouteBuilder MapCardEndpoints(this IEndpointRouteBuilder app)
    {
        // Someone else's card looks like one that doesn't exist.
        app.MapGet("/cards/{id:guid}", async (Guid id, ICards cards, CancellationToken cancellationToken) =>
            await cards.FindAsync(id, cancellationToken) is { } card
                ? Results.Ok(CardResponse.From(card))
                : Results.NotFound());

        // Planning asks this for the plan, so keep the fields.
        app.MapGet("/cards/due", async (ICards cards, CardsForToday today, CancellationToken cancellationToken) =>
            new DueCardsResponse(await cards.CountDueAsync(cancellationToken), await today.CountNewCardsLeftAsync(cancellationToken)));

        app.MapGet("/cards/today", TodayAsync);

        // Planning asks this for a session's result, never ask it back
        app.MapGet("/cards/learned", LearnedAsync);

        app.MapGet("/cards/own-counts", async (ICards cards, CancellationToken cancellationToken) =>
            new OwnCardsResponse([.. (await cards.CountOwnAsync(cancellationToken)).Select(topic => new OwnCardsOfTopic(topic.TopicId, topic.Count))]));

        app.MapGet("/cards/without-topic", async (ICards cards, CancellationToken cancellationToken) =>
        {
            var (count, oldest) = await cards.WithoutTopicAsync(WithoutTopicLimit, cancellationToken);
            return new CardsWithoutTopicResponse(count, [.. oldest.Select(CardResponse.From)]);
        });
        app.MapPut("/cards/without-topic/topic", AssignWithoutTopicAsync);

        app.MapPost("/cards", CreateAsync);
        app.MapPost("/cards/from-answer", CreateFromAnswerAsync);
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

    // Planning gives the minutes of its block, the learning view the topics and a limit.
    private static async Task<IResult> TodayAsync(
        int? minutes,
        int? limit,
        [FromQuery(Name = "topicId")] Guid[] topicIds,
        [FromQuery(Name = "sessionId")] Guid[] sessionIds,
        CardsForToday today,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        if (minutes is < 1 or > DailyCards.MaxMinutes)
        {
            errors["minutes"] = [MinutesInvalid];
        }

        if (limit is < 1 or > DailyCards.MaxLimit)
        {
            errors["limit"] = [LimitInvalid];
        }

        if (topicIds.Length > DailyCards.MaxTopics)
        {
            errors["topicId"] = [TooManyTopics];
        }

        if (sessionIds.Length > DailyCards.MaxSessions)
        {
            errors["sessionId"] = [TooManySessions];
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var picked = await today.PickAsync(new CardsWanted(topicIds, minutes, limit) { SessionIds = sessionIds }, cancellationToken);
        return Results.Ok(new TodaysCardsResponse(
            [.. picked.Cards.Select(CardResponse.From)], picked.RemainingDue, picked.NewCardLimitReached, picked.MasteryAvailable));
    }

    // counts cards, a card rated twice is still one
    private static async Task<IResult> LearnedAsync(
        [FromQuery(Name = "sessionId")] Guid[] sessionIds, ICards cards, CancellationToken cancellationToken)
    {
        var error = sessionIds.Length > DailyCards.MaxSessions ? TooManySessions
            : sessionIds.Length == 0 || sessionIds.Contains(Guid.Empty) ? SessionMissing
            : null;
        if (error is not null)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["sessionId"] = [error] });
        }

        var learned = await cards.CountLearnedAsync(sessionIds, cancellationToken);
        return Results.Ok(new LearnedCardsResponse(learned.Cards, learned.Reviews, learned.LastReviewedAt));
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

    private static async Task<IResult> CreateFromAnswerAsync(
        AnswerToSave request, IAnswerSource answers, ICards cards, CancellationToken cancellationToken)
    {
        if (request.AnswerId is not { } answerId || answerId == Guid.Empty)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["answerId"] = [AnswerMissing] });
        }

        WrongAnswer answer;
        try
        {
            answer = await answers.FindAsync(answerId, cancellationToken);
        }
        catch (AnswerSourceUnavailableException)
        {
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: AssessmentUnavailable);
        }

        if (answer.Question is not { } question)
        {
            return answer.Refusal switch
            {
                AnswerRefusal.NotWrong => Conflict("notWrong", AnswerNotWrong),
                AnswerRefusal.Flagged => Conflict("flagged", QuestionFlagged),
                _ => Results.NotFound(),
            };
        }

        var saved = await cards.SaveMistakeAsync(question, cancellationToken);
        return saved.Outcome switch
        {
            MistakeOutcome.Saved => Results.Created($"/cards/{saved.Card!.Id}", new SavedCardResponse(CardResponse.From(saved.Card), false)),
            MistakeOutcome.AlreadySaved => Results.Ok(new SavedCardResponse(CardResponse.From(saved.Card!), true)),
            MistakeOutcome.Flagged => Conflict("flagged", CardFlagged),
            MistakeOutcome.Removed => Conflict("removed", CardRemoved),
            MistakeOutcome.TooLong => Conflict("tooLong", QuestionTooLong),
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

        if (request.Explanation?.Trim().Length > Card.ExplanationMaxLength)
        {
            errors["explanation"] = [ExplanationTooLong];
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

        var edited = await cards.EditAsync(id, text, request.Explanation, topic, cancellationToken);
        return edited switch
        {
            { Card: { } changed } => Results.Ok(CardResponse.From(changed)),
            { Error: TopicError.Hidden } => Hidden(),
            { Error: TopicError.NotFound } => TopicNotFound(),
            _ => Results.NotFound(),
        };
    }

    private static async Task<IResult> AssignWithoutTopicAsync(
        TopicToAssign request, ITopicSource topics, ICards cards, CancellationToken cancellationToken)
    {
        if (request.TopicId is not { } topicId || topicId == Guid.Empty)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["topicId"] = [CardsTopicMissing] });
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

        if (topic is null)
        {
            return TopicNotFound();
        }

        var assigned = await cards.AssignWithoutTopicAsync(topic, cancellationToken);
        return assigned.Error switch
        {
            null => Results.Ok(new AssignedCardsResponse(assigned.Count)),
            TopicError.Hidden => Hidden(),
            _ => TopicNotFound(),
        };
    }

    private static async Task<IResult> SetSuspendedAsync(Guid id, bool suspended, ICards cards, CancellationToken cancellationToken) =>
        await cards.SetSuspendedAsync(id, suspended, cancellationToken) is { } card
            ? Results.Ok(CardResponse.From(card))
            : Results.NotFound();

    private static IResult Unavailable() =>
        Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: KnowledgeUnavailable);

    private static IResult Hidden() => Conflict("topicHidden", TopicHidden);

    private static IResult Conflict(string code, string detail) => Results.Problem(
        statusCode: StatusCodes.Status409Conflict,
        detail: detail,
        extensions: new Dictionary<string, object?> { ["code"] = code });

    // The code tells it apart from a missing card.
    private static IResult TopicNotFound() => Results.Problem(
        statusCode: StatusCodes.Status404NotFound,
        extensions: new Dictionary<string, object?> { ["code"] = "topicNotFound" });
}

internal sealed record NewCard(Guid? TopicId, string? Front, string? Back, bool BothDirections = false);

// AnswerId is the attempt in Assessment, the answerId of its learning record.
internal sealed record AnswerToSave(Guid? AnswerId);

internal sealed record SavedCardResponse(CardResponse Card, bool AlreadySaved);

// Without an explanation the old one stays, an empty one removes it.
internal sealed record ChangedCard(string? Front, string? Back, Guid? TopicId = null, string? Explanation = null);

internal sealed record DueCardsResponse(IReadOnlyList<DueTopic> Topics, int NewCardsLeft);

internal sealed record TodaysCardsResponse(
    IReadOnlyList<CardResponse> Cards, int RemainingDue, bool NewCardLimitReached, bool MasteryAvailable);

// Reviews: how many ratings LearningEngine should have. LastReviewedAt in UTC.
internal sealed record LearnedCardsResponse(int Cards, int Reviews, DateTime? LastReviewedAt);

internal sealed record OwnCardsResponse(IReadOnlyList<OwnCardsOfTopic> Topics);

internal sealed record OwnCardsOfTopic(Guid TopicId, int OwnCards);

internal sealed record CardsWithoutTopicResponse(int Count, IReadOnlyList<CardResponse> Cards);

internal sealed record TopicToAssign(Guid? TopicId);

internal sealed record AssignedCardsResponse(int Assigned);

internal sealed record NewCardsResponse(IReadOnlyList<CardResponse> Cards);

internal sealed record CardResponse(
    Guid Id, Guid TopicId, string Front, string Back, Guid? PairId, DateOnly? DueOn, int NextReviewNumber, bool Suspended,
    string? Explanation, CardSourceResponse? Source, string Origin, bool TextChanged, bool AiGenerated)
{
    public static CardResponse From(Card card) =>
        new(card.Id, card.TopicId, card.Front, card.Back, card.PairId, card.DueOn, card.NextReviewNumber, card.Suspended,
            card.Explanation, CardSourceResponse.Of(card), CardOrigins.NameOf(card.Origin), card.TextChanged,
            AiGenerated: card.Origin != CardOrigin.Own);
}

// The same fields as the source of a question, null for a card the user wrote.
internal sealed record CardSourceResponse(Guid DocumentId, Guid SectionId, string Model, string PromptVersion)
{
    public static CardSourceResponse? Of(Card card) => card.Source is { } source
        ? new(source.DocumentId, source.SectionId, source.ModelId, source.PromptVersion)
        : null;
}