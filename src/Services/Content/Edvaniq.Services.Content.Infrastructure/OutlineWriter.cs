using Edvaniq.BuildingBlocks.AI;
using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;
using Edvaniq.Services.Content.Infrastructure.Ai;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Edvaniq.Services.Content.Infrastructure;

// Writes requested outlines oldest first like SummaryWriter. Subject and goal never reach the log.
public sealed partial class OutlineWriter(
    IServiceScopeFactory scopes,
    IChatClient ai,
    TestDoubleAi testDouble,
    IOptions<AnalysisOptions> options,
    IModeration moderation,
    AiUsageLog usage,
    TimeProvider time,
    ILogger<OutlineWriter> logger) : BackgroundService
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

    // How many outlines it took.
    public async Task<int> WriteWaitingAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        List<Guid> waiting;
        using (var scope = scopes.CreateScope())
        {
            waiting = await scope.ServiceProvider.GetRequiredService<ContentDbContext>().TopicOutlines
                .IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
                .Where(outline => outline.Status == OutlineStatus.Pending && (outline.NextAttemptAt == null || outline.NextAttemptAt <= now))
                .OrderBy(outline => outline.NextAttemptAt ?? outline.CreatedAt)
                .Select(outline => outline.Id)
                .Take(Batch)
                .ToListAsync(cancellationToken);
        }

        foreach (var id in waiting)
        {
            await WriteAsync(id, cancellationToken);
        }

        return waiting.Count;
    }

    public async Task WriteAsync(Guid outlineId, CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ContentDbContext>();
        var outline = await db.TopicOutlines.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .SingleOrDefaultAsync(item => item.Id == outlineId, cancellationToken);
        if (outline is not { Status: OutlineStatus.Pending })
        {
            return;
        }

        var started = time.GetTimestamp();
        LearnerProfile? profile;
        try
        {
            profile = await scope.ServiceProvider.GetRequiredService<IGoalProfiles>().OfAsync(outline.LearningGoalId, cancellationToken);
        }
        catch (LearningGoalUnavailableException)
        {
            LogNoGoal(outline.Id, "unavailable");
            await FailAsync(db, outline, DocumentFailures.GoalUnavailable, cancellationToken);
            return;
        }

        if (profile is null)
        {
            LogNoGoal(outline.Id, "gone");
            await FailAsync(db, outline, DocumentFailures.GoalGone, cancellationToken);
            return;
        }

        var inputHash = TopicOutlineGeneration.InputHash(outline, profile);
        if (await EarlierAsync(db, outline, inputHash, cancellationToken) is { } earlier)
        {
            outline.Reuse(earlier, time.GetUtcNow().UtcDateTime);
            await TakeOverAsync(scope.ServiceProvider, db, outline, cancellationToken);
            if (await SavedAsync(db, outline, cancellationToken))
            {
                LogReused(outline.Id, earlier.Id);
            }

            return;
        }

        // Other jobs of the user may have used up the day since the request
        var quota = scope.ServiceProvider.GetRequiredService<IGenerationQuota>();
        if ((await quota.StateOfAsync(outline.OwnerId, cancellationToken)).Left == 0)
        {
            LogQuotaUsedUp(outline.Id);
            await FailAsync(db, outline, DocumentFailures.GenerationsUsedUp(time.GetUtcNow().UtcDateTime), cancellationToken);
            return;
        }

        var chat = outline.UsesTestDouble ? testDouble.Client : ai;
        IReadOnlyList<string> asked = outline.Goal is null ? [outline.Subject] : [outline.Subject, outline.Goal];
        if (!await PassesAsync(db, quota, outline, chat, asked, DocumentFailures.OutlineRequestInappropriate, cancellationToken))
        {
            return;
        }

        var checks = new List<OutlineCheck>();
        var answer = await chat.AskAsync(
            [
                new ChatMessage(ChatRole.System, TopicOutlineGeneration.System(profile, outline)),
                new ChatMessage(ChatRole.User, TopicOutlineGeneration.User(outline.Subject, outline.Goal)),
            ],
            text =>
            {
                var check = TopicOutlineGeneration.Check(text, outline);
                checks.Add(check);
                return check.Topics is null ? null : check;
            },
            new StructuredRequest(AiTimeout, outline.Direct ? ContentAi.DirectOutlineFormat : ContentAi.OutlineFormat),
            time,
            cancellationToken);
        await usage.RecordOutlineAsync(
            outline, AiAttempt.Outline, TopicOutlineGeneration.VersionOf(outline), answer.Tries, ContentAi.ModelOf(chat, null), cancellationToken);

        if (answer.Failure is { } failure)
        {
            await WaitOrFailAsync(db, outline, failure, cancellationToken);
            return;
        }

        if (answer.Value is not { Topics: { } topics } found)
        {
            foreach (var (check, attempt) in checks.Zip(answer.Tries.Where(attempt => attempt.Outcome == AiTryOutcome.Unusable)))
            {
                LogRefused(outline.Id, attempt.Number, check.Refusal, attempt.OutputTokens, attempt.FinishReason);
            }

            LogUnusable(outline.Id, answer.Attempts);
            quota.Charge(outline);
            await FailAsync(db, outline, DocumentFailures.OutlineUnusable, cancellationToken);
            return;
        }

        if (!await PassesAsync(
            db, quota, outline, chat, [found.Areas is null ? TopicOutlineGeneration.Text(topics) : string.Join('\n', found.Areas)], DocumentFailures.OutlineInappropriate, cancellationToken))
        {
            return;
        }

        var (model, version, ready) = (ContentAi.ModelOf(chat, answer.ModelId), TopicOutlineGeneration.VersionOf(outline), time.GetUtcNow().UtcDateTime);
        if (found.Areas is { } areas)
        {
            outline.AskBack(areas, model, version, inputHash, ready);
        }
        else
        {
            outline.Finish(topics, model, version, inputHash, ready);
            await TakeOverAsync(scope.ServiceProvider, db, outline, cancellationToken);
        }

        quota.Charge(outline);
        if (await SavedAsync(db, outline, cancellationToken))
        {
            LogReady(outline.Id, topics.Count, topics.Sum(topic => topic.Subtopics.Count), (long)time.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    // Saved together with the outline. With texts already there it stays a proposal
    private async Task TakeOverAsync(IServiceProvider services, ContentDbContext db, TopicOutline outline, CancellationToken cancellationToken)
    {
        if (!outline.Direct || outline.AreasJson is not null
            || await db.DeletedLearningGoals.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
                .AnyAsync(goal => goal.OwnerId == outline.OwnerId && goal.LearningGoalId == outline.LearningGoalId, cancellationToken)
            || await db.Lessons.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
                .AnyAsync(lesson => lesson.OwnerId == outline.OwnerId && lesson.LearningGoalId == outline.LearningGoalId, cancellationToken))
        {
            return;
        }

        TopicOutlines.Confirm(db, services.GetRequiredService<IEventOutbox>(), outline, outline.TopicList(), time.GetUtcNow().UtcDateTime);
    }

    private static Task<TopicOutline?> EarlierAsync(
        ContentDbContext db, TopicOutline outline, string inputHash, CancellationToken cancellationToken) =>
        db.TopicOutlines.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .AsNoTracking()
            .Where(item => item.OwnerId == outline.OwnerId && item.InputHash == inputHash && item.Status == OutlineStatus.Ready)
            .OrderByDescending(item => item.ReadyAt)
            .FirstOrDefaultAsync(cancellationToken);

    // False once it is flagged or waits for the check, both are saved then
    private async Task<bool> PassesAsync(
        ContentDbContext db, IGenerationQuota quota, TopicOutline outline, IChatClient chat, IReadOnlyList<string> texts,
        DocumentFailure flagged, CancellationToken cancellationToken)
    {
        var verdict = await moderation.CheckAsync(outline, chat, texts, cancellationToken);
        if (verdict.Failure is { } failure)
        {
            // Only an outage is free, here the AI did answer
            if (failure is ModerationUnreadableException)
            {
                quota.Charge(outline);
            }

            await WaitOrFailAsync(db, outline, failure, cancellationToken);
            return false;
        }

        if (verdict.Flagged)
        {
            // The AI has answered, a refused text costs like a good one
            quota.Charge(outline);
            await FailAsync(db, outline, flagged, cancellationToken);
            return false;
        }

        return true;
    }

    private async Task WaitOrFailAsync(ContentDbContext db, TopicOutline outline, Exception failure, CancellationToken cancellationToken)
    {
        if (Handle(outline, failure) is { } reason)
        {
            await FailAsync(db, outline, reason, cancellationToken);
        }
        else
        {
            await SavedAsync(db, outline, cancellationToken);
        }
    }

    // Like SummaryWriter: null while it only waits, else the reason to fail with.
    private DocumentFailure? Handle(TopicOutline outline, Exception failure)
    {
        if (failure is AiPausedException or AiBudgetExhaustedException)
        {
            LogStopped(outline.Id, failure.GetType().Name);
            return failure is AiPausedException ? DocumentFailures.AiPaused : DocumentFailures.AiBudgetReached;
        }

        var now = time.GetUtcNow().UtcDateTime;
        if (AiFailure.IsTransient(failure) && outline.Postpone(now, OutageDelays, AiFailure.RetryAfter(failure, now)))
        {
            LogPostponed(outline.Id, failure.GetType().Name, outline.NextAttemptAt);
            return null;
        }

        LogUnavailable(outline.Id, failure.GetType().Name);
        return DocumentFailures.AiUnavailable;
    }

    private async Task FailAsync(ContentDbContext db, TopicOutline outline, DocumentFailure failure, CancellationToken cancellationToken)
    {
        outline.Fail(failure);
        await SavedAsync(db, outline, cancellationToken);
    }

    // #540: the outline went with its deleted learning goal meanwhile, no error, the round goes on
    private async Task<bool> SavedAsync(ContentDbContext db, TopicOutline outline, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            var charges = OpenCharges.Of(db);
            db.ChangeTracker.Clear();
            if (await db.TopicOutlines.IgnoreQueryFilters([ServiceDbContext.OwnerFilter]).AnyAsync(item => item.Id == outline.Id, cancellationToken))
            {
                throw;
            }

            await OpenCharges.SaveAsync(db, charges, cancellationToken);
            LogRemovedMeanwhile(outline.Id);
            return false;
        }
    }

    [LoggerMessage(EventId = 33940, Level = LogLevel.Error, Message = "A round of outlines failed ({Error}), the next starts in {Interval}")]
    private partial void LogRoundFailed(string error, TimeSpan interval);

    [LoggerMessage(EventId = 33941, Level = LogLevel.Information, Message = "Outline {OutlineId} is ready: {Topics} topics, {Subtopics} subtopics, written in {DurationMs} ms")]
    private partial void LogReady(Guid outlineId, int topics, int subtopics, long durationMs);

    [LoggerMessage(EventId = 33942, Level = LogLevel.Warning, Message = "The AI answered no usable outline {OutlineId} in {Attempts} attempts, it is marked as failed")]
    private partial void LogUnusable(Guid outlineId, int attempts);

    [LoggerMessage(EventId = 33943, Level = LogLevel.Warning, Message = "Attempt {Attempt} of outline {OutlineId} is refused ({Refusal}): {OutputTokens} output tokens, finish {FinishReason}")]
    private partial void LogRefused(Guid outlineId, int attempt, OutlineRefusal? refusal, long outputTokens, string? finishReason);

    [LoggerMessage(EventId = 33944, Level = LogLevel.Warning, Message = "The learning goal of outline {OutlineId} is {State} at Planning, it is marked as failed")]
    private partial void LogNoGoal(Guid outlineId, string state);

    [LoggerMessage(EventId = 33945, Level = LogLevel.Warning, Message = "The AI is stopped for outline {OutlineId} ({Reason}), it is marked as failed")]
    private partial void LogStopped(Guid outlineId, string reason);

    [LoggerMessage(EventId = 33946, Level = LogLevel.Warning, Message = "The AI is unavailable for outline {OutlineId} ({Error}), it waits until {NextAttemptAt}")]
    private partial void LogPostponed(Guid outlineId, string error, DateTime? nextAttemptAt);

    [LoggerMessage(EventId = 33947, Level = LogLevel.Error, Message = "The AI refused outline {OutlineId} ({Error}), it is marked as failed")]
    private partial void LogUnavailable(Guid outlineId, string error);

    [LoggerMessage(EventId = 33976, Level = LogLevel.Information, Message = "Outline {OutlineId} went with its learning goal meanwhile, its topics were not saved")]
    private partial void LogRemovedMeanwhile(Guid outlineId);

    [LoggerMessage(EventId = 33974, Level = LogLevel.Information, Message = "Outline {OutlineId} is ready with the topics of outline {EarlierId}, the AI was not asked")]
    private partial void LogReused(Guid outlineId, Guid earlierId);

    [LoggerMessage(EventId = 33975, Level = LogLevel.Information, Message = "No generation is left today for outline {OutlineId}, it is marked as failed")]
    private partial void LogQuotaUsedUp(Guid outlineId);
}