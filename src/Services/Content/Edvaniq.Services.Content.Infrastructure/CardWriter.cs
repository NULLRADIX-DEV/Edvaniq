using Edvaniq.BuildingBlocks.AI;
using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Contracts;
using Edvaniq.Services.Content.Domain;
using Edvaniq.Services.Content.Infrastructure.Ai;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Edvaniq.Services.Content.Infrastructure;

// The cards go out in the save that ends the round, a request that is gone sends nothing
public sealed partial class CardWriter(
    IServiceScopeFactory scopes,
    IChatClient ai,
    TestDoubleAi testDouble,
    IOptions<AnalysisOptions> options,
    AiAnswers answers,
    IModeration moderation,
    TimeProvider time,
    ILogger<CardWriter> logger) : BackgroundService
{
    public int Batch { get; set; } = 10;

    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

    public TimeSpan AiTimeout { get; set; } = options.Value.AiTimeout;

    public IReadOnlyList<TimeSpan> OutageDelays { get; set; } = Document.OutageDelays;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                try
                {
                    if (await WriteWaitingAsync(stoppingToken) == Batch)
                    {
                        continue;
                    }
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    LogRoundFailed(ContentLog.Describe(exception), Interval);
                }

                await Task.Delay(Interval, time, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async Task<int> WriteWaitingAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        List<WaitingDocument> waiting;
        using (var scope = scopes.CreateScope())
        {
            waiting = await scope.ServiceProvider.GetRequiredService<ContentDbContext>().CardRequests
                .IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
                .Where(request => request.Status == CardRequestStatus.Pending && (request.NextAttemptAt == null || request.NextAttemptAt <= now))
                .OrderBy(request => request.NextAttemptAt ?? request.RequestedAt)
                .Select(request => new WaitingDocument(request.Id, request.OwnerId, request.NextAttemptAt ?? request.RequestedAt))
                .Take(FairOrder.MaxCandidates)
                .ToListAsync(cancellationToken);
        }

        var next = FairOrder.Of(waiting, Batch);
        foreach (var id in next)
        {
            await WriteAsync(id, cancellationToken);
        }

        return next.Count;
    }

    public async Task WriteAsync(Guid requestId, CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<ContentDbContext>();
        var request = await db.CardRequests.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Include(item => item.Sections)
            .SingleOrDefaultAsync(item => item.Id == requestId, cancellationToken);
        if (request is not { Status: CardRequestStatus.Pending } || request.NextAttemptAt > time.GetUtcNow().UtcDateTime)
        {
            return;
        }

        var started = time.GetTimestamp();
        var quota = services.GetRequiredService<IGenerationQuota>();
        int? lastRound = (await quota.LastRoundsAsync([request.TopicId], cancellationToken)).TryGetValue(request.TopicId, out var last) ? last : null;
        var (documents, texts) = await MaterialAsync(db, request, cancellationToken);
        if (texts.Count == 0)
        {
            await FailAsync(DocumentFailures.CardsNoMaterial);
            return;
        }

        var sectionIds = texts.Select(item => item.SectionId).ToList();
        var first = documents[texts[0].DocumentId];
        var demo = texts.All(item => documents[item.DocumentId].Origin == DocumentOrigin.Demo);

        LearnerProfile? profile;
        IReadOnlyList<string> fronts;
        try
        {
            // The demo answers were written for the default profile
            profile = demo || request.LearningGoalId is not { } goal || goal == Guid.Empty
                ? LearnerProfile.Default
                : await services.GetRequiredService<IGoalProfiles>().OfAsync(goal, cancellationToken);
            fronts = await services.GetRequiredService<ICardFronts>().OfTopicAsync(request.TopicId, cancellationToken);
        }
        catch (Exception exception) when (exception is LearningGoalUnavailableException or CardFrontsUnavailableException)
        {
            var reason = exception is LearningGoalUnavailableException ? DocumentFailures.GoalUnavailable : DocumentFailures.KnownCardsUnavailable;
            await WaitOrFailAsync(exception, retryAfter: null, reason);
            return;
        }

        if (profile is null)
        {
            await FailAsync(DocumentFailures.GoalGone);
            return;
        }

        var known = fronts.Select(QuestionGeneration.KeyOf).ToHashSet(StringComparer.Ordinal);
        if (request.AwaitsDelivery(known, time.GetUtcNow().UtcDateTime))
        {
            request.WaitUntil(time.GetUtcNow().UtcDateTime + Interval);
            await SavedAsync(db, request, cancellationToken);
            return;
        }

        known.UnionWith(request.Keys);
        if (!demo && !request.Charged && !(await quota.StateOfAsync(request.OwnerId, cancellationToken)).Allows(1))
        {
            await FailAsync(DocumentFailures.GenerationsUsedUp(time.GetUtcNow().UtcDateTime));
            return;
        }

        // The first document stands for the material in the cost log
        var chat = ContentAi.For(first, ai, testDouble);
        var answer = await answers.AskAsync(
            first,
            AiAttempt.Cards,
            CardGeneration.PromptVersion,
            AiReference.Topic(request.TopicId),
            chat,
            [
                new ChatMessage(ChatRole.System, CardGeneration.System(profile, CardGeneration.CountFor(texts.Select(item => item.Text)))),
                new ChatMessage(ChatRole.User, CardGeneration.User(texts.Select(item => item.Text), fronts)),
            ],
            text => CardGeneration.Read(text, sectionIds),
            new StructuredRequest(AiTimeout, ContentAi.CardsFormat),
            cancellationToken,
            // The user may have deleted every card of the stored answer
            reusable: cards => cards.Count == 0 || cards.Any(IsNew));
        if (answer.Failure is { } failure)
        {
            await HandleAsync(failure);
            return;
        }

        // A stored answer costs nothing, the demo neither
        if (!demo && !request.Charged && (answer.Attempts > 0 || lastRound is null))
        {
            quota.Charge(first, request.TopicId, lastRound + 1 ?? 0);
            request.MarkCharged();
        }

        if (answer.Value is not { } drafts)
        {
            await FailAsync(DocumentFailures.CardsUnusable);
            return;
        }

        List<CardDraft> fresh = [.. drafts.Where(IsNew)];
        if (fresh.Count > 0)
        {
            var verdict = await moderation.CheckAsync(
                first, chat, [.. fresh.Select(card => string.Join('\n', card.Front, card.Back))], AiReference.Topic(request.TopicId), cancellationToken);
            if (verdict.Failure is { } checkFailed)
            {
                await HandleAsync(checkFailed);
                return;
            }

            if (verdict.Flagged)
            {
                await FailAsync(DocumentFailures.CardsInappropriate);
                return;
            }
        }

        // An event names one document, a topic may have material from several
        var model = ContentAi.ModelOf(chat, answer.ModelId);
        var outbox = services.GetRequiredService<IEventOutbox>();
        var documentOf = texts.ToDictionary(item => item.SectionId, item => item.DocumentId);
        foreach (var cards in fresh.GroupBy(card => documentOf[card.SectionId]))
        {
            outbox.Add(new ItemsGenerated(
                request.OwnerId, cards.Key, TopicPosition: 0,
                [.. cards.Select(card => new GeneratedItem(
                    Guid.NewGuid(), ItemKind.Card, cards.Key, card.SectionId, model, CardGeneration.PromptVersion, null,
                    new GeneratedCard(card.Front, card.Back)))],
                request.TopicId));
        }

        request.Finish([.. fresh.Select(card => QuestionGeneration.KeyOf(card.Front))], time.GetUtcNow().UtcDateTime);
        if (await SavedAsync(db, request, cancellationToken))
        {
            LogReady(request.Id, fresh.Count, drafts.Count - fresh.Count, (long)time.GetElapsedTime(started).TotalMilliseconds);
        }

        bool IsNew(CardDraft card) => !known.Contains(QuestionGeneration.KeyOf(card.Front));

        async Task FailAsync(DocumentFailure reason)
        {
            LogFailed(request.Id, reason.Code);
            request.Fail(reason);
            await SavedAsync(db, request, cancellationToken);
        }

        async Task HandleAsync(Exception exception)
        {
            if (exception is AiPausedException or AiBudgetExhaustedException)
            {
                await FailAsync(exception is AiPausedException ? DocumentFailures.AiPaused : DocumentFailures.AiBudgetReached);
            }
            else if (AiFailure.IsTransient(exception))
            {
                await WaitOrFailAsync(exception, AiFailure.RetryAfter(exception, time.GetUtcNow().UtcDateTime), DocumentFailures.AiUnavailable);
            }
            else
            {
                LogRefused(request.Id, exception.GetType().Name);
                await FailAsync(DocumentFailures.AiUnavailable);
            }
        }

        async Task WaitOrFailAsync(Exception exception, TimeSpan? retryAfter, DocumentFailure reason)
        {
            if (!request.Postpone(time.GetUtcNow().UtcDateTime, OutageDelays, retryAfter))
            {
                await FailAsync(reason);
                return;
            }

            LogPostponed(request.Id, exception.GetType().Name, request.NextAttemptAt);
            await SavedAsync(db, request, cancellationToken);
        }
    }

    private static async Task<(Dictionary<Guid, Document> Documents, List<(Guid DocumentId, Guid SectionId, string Text)> Texts)> MaterialAsync(
        ContentDbContext db, CardRequest request, CancellationToken cancellationToken)
    {
        var sectionIds = request.Sections.Select(section => section.SectionId).ToList();
        var documentIds = request.Sections.Select(section => section.DocumentId).Distinct().ToList();
        var stored = await db.Sections.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(section => sectionIds.Contains(section.Id)).ToDictionaryAsync(section => section.Id, cancellationToken);
        var documents = await db.Documents.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(document => documentIds.Contains(document.Id)).ToDictionaryAsync(document => document.Id, cancellationToken);
        return (documents, [.. request.Sections
            .OrderBy(section => section.Position)
            .Where(section => stored.ContainsKey(section.SectionId) && documents.ContainsKey(section.DocumentId))
            .Select(section => (
                section.DocumentId,
                section.SectionId,
                documents[section.DocumentId].Text.Substring(stored[section.SectionId].Start, stored[section.SectionId].Length)))]);
    }

    // False if the request went with its material, only the charge stays then
    private async Task<bool> SavedAsync(ContentDbContext db, CardRequest request, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException)
        {
            var charges = OpenCharges.Of(db);
            db.ChangeTracker.Clear();
            if (await db.CardRequests.IgnoreQueryFilters([ServiceDbContext.OwnerFilter]).AnyAsync(item => item.Id == request.Id, cancellationToken))
            {
                throw;
            }

            await OpenCharges.SaveAsync(db, charges, cancellationToken);
            LogRemovedMeanwhile(request.Id);
            return false;
        }
    }

    // Never a front, a back or material, not even in an error message
    [LoggerMessage(EventId = 34300, Level = LogLevel.Error, Message = "A round of card requests failed ({Error}), the next starts in {Interval}")]
    private partial void LogRoundFailed(string error, TimeSpan interval);

    [LoggerMessage(EventId = 34301, Level = LogLevel.Information, Message = "Card request {RequestId} is ready: {Cards} new cards, {Repeats} repeats dropped, written in {DurationMs} ms")]
    private partial void LogReady(Guid requestId, int cards, int repeats, long durationMs);

    [LoggerMessage(EventId = 34302, Level = LogLevel.Warning, Message = "Card request {RequestId} is marked as failed ({Code})")]
    private partial void LogFailed(Guid requestId, FailureCode code);

    [LoggerMessage(EventId = 34303, Level = LogLevel.Warning, Message = "Card request {RequestId} could not go on ({Error}), it waits until {NextAttemptAt}")]
    private partial void LogPostponed(Guid requestId, string error, DateTime? nextAttemptAt);

    [LoggerMessage(EventId = 34304, Level = LogLevel.Error, Message = "The AI refused card request {RequestId} ({Error})")]
    private partial void LogRefused(Guid requestId, string error);

    [LoggerMessage(EventId = 34305, Level = LogLevel.Information, Message = "Card request {RequestId} went with its material while it was written, no card was sent")]
    private partial void LogRemovedMeanwhile(Guid requestId);
}