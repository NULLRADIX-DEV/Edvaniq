using Edvaniq.BuildingBlocks.AI;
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

// #563: writes the texts of confirmed outlines. No name or text reaches the log
public sealed partial class LessonWriter(
    IServiceScopeFactory scopes,
    IChatClient ai,
    TestDoubleAi testDouble,
    IOptions<AnalysisOptions> options,
    AiAnswers answers,
    IModeration moderation,
    TimeProvider time,
    ILogger<LessonWriter> logger) : BackgroundService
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

    // How many texts it took.
    public async Task<int> WriteWaitingAsync(CancellationToken cancellationToken)
    {
        var waiting = await WaitingAsync(cancellationToken);
        foreach (var id in waiting)
        {
            await WriteAsync(id, cancellationToken);
        }

        return waiting.Count;
    }

    // Users take turns. While the AI is stopped only the test double goes on
    public async Task<IReadOnlyList<Guid>> WaitingAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        using var scope = scopes.CreateScope();
        var stopped = await scope.ServiceProvider.GetRequiredService<IAiSwitch>().IsPausedAsync(cancellationToken)
            || (await scope.ServiceProvider.GetRequiredService<IAiBudget>().StateAsync(cancellationToken)).Exhausted;
        var due = scope.ServiceProvider.GetRequiredService<ContentDbContext>().Documents
            .IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(document => document.Origin == DocumentOrigin.Synthetic && document.Status == DocumentStatus.Uploaded)
            .Where(document => document.NextAttemptAt == null || document.NextAttemptAt <= now)
            .Where(document => !stopped || document.UsesTestDouble);
        var oldest = await due
            .Where(document => document.CreatedAt == due.Where(other => other.OwnerId == document.OwnerId).Min(other => other.CreatedAt))
            .Select(document => new WaitingDocument(document.Id, document.OwnerId, document.CreatedAt))
            .ToListAsync(cancellationToken);
        var rest = await due
            .OrderBy(document => document.CreatedAt)
            .Select(document => new WaitingDocument(document.Id, document.OwnerId, document.CreatedAt))
            .Take(FairOrder.MaxCandidates)
            .ToListAsync(cancellationToken);
        return FairOrder.Of([.. oldest, .. rest], Batch);
    }

    public async Task WriteAsync(Guid documentId, CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ContentDbContext>();
        var document = await db.Documents.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .SingleOrDefaultAsync(item => item.Id == documentId, cancellationToken);
        var lesson = await db.Lessons.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .SingleOrDefaultAsync(item => item.DocumentId == documentId, cancellationToken);
        if (document is not { WaitsForLesson: true } || lesson is null || document.NextAttemptAt > time.GetUtcNow().UtcDateTime)
        {
            return;
        }

        var outline = await db.TopicOutlines.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == lesson.OutlineId, cancellationToken);
        if (outline is null)
        {
            document.Fail(DocumentFailures.GoalGone);
            lesson.Stop();
            await SavedAsync(db, document, cancellationToken);
            return;
        }

        var started = time.GetTimestamp();
        var quota = scope.ServiceProvider.GetRequiredService<IGenerationQuota>();
        int? lastRound = (await quota.LastRoundsAsync([documentId], cancellationToken)).TryGetValue(documentId, out var last) ? last : null;
        if (await QuotaWaitAsync(db, quota, lesson, cancellationToken) is { } resetsAt)
        {
            LogWaitsForQuota(documentId, lesson.Generations, resetsAt);
            document.WaitForQuota(resetsAt);
            lesson.Stop();
            await SavedAsync(db, document, cancellationToken);
            return;
        }

        var profile = await GoalContext.ProfileOfAsync(document, scope.ServiceProvider.GetRequiredService<IGoalProfiles>(), logger, cancellationToken);
        if (profile is null)
        {
            lesson.Stop();
            await SavedAsync(db, document, cancellationToken);
            return;
        }

        lesson.Start(time.GetUtcNow().UtcDateTime);
        if (!await SavedAsync(db, document, cancellationToken))
        {
            return;
        }

        var chat = ContentAi.For(document, ai, testDouble);
        var topic = outline.TopicList()[lesson.Position];

        // The AI's own names were checked with the outline
        if (outline.NewNamesOf(topic) is { Count: > 0 } names
            && !await PassesAsync([string.Join('\n', names)], asked: lastRound is null))
        {
            return;
        }

        var checks = new List<LessonCheck>();
        var answer = await answers.AskAsync(
            document,
            AiAttempt.Lesson,
            LessonGeneration.PromptVersion,
            default,
            chat,
            [
                new ChatMessage(ChatRole.System, LessonGeneration.System(profile)),
                new ChatMessage(ChatRole.User, LessonGeneration.User(outline.Subject, topic)),
            ],
            text =>
            {
                var check = LessonGeneration.Check(text, LessonGeneration.TextsFor(topic));
                checks.Add(check);
                return check.Texts;
            },
            new StructuredRequest(AiTimeout, ContentAi.LessonFormat),
            cancellationToken);
        if (answer.Failure is { } failure)
        {
            await WaitOrFailAsync(db, document, lesson, failure, cancellationToken);
            return;
        }

        if (answer.Value is not { } texts)
        {
            foreach (var (check, attempt) in checks.Zip(answer.Tries.Where(attempt => attempt.Outcome == AiTryOutcome.Unusable)))
            {
                LogRefused(documentId, attempt.Number, check.Refusal, attempt.OutputTokens, attempt.FinishReason);
            }

            LogUnusable(documentId, answer.Attempts);
            await FailAsync(DocumentFailures.LessonUnusable, asked: true);
            return;
        }

        // A stored answer from before a crash or a retry costs nothing twice
        var asked = answer.Attempts > 0 || lastRound is null;
        if (!await PassesAsync(texts, asked))
        {
            return;
        }

        db.Sections.AddRange(document.TakeLesson(lesson.Sections(), texts, time.GetUtcNow().UtcDateTime));
        lesson.Finish(ContentAi.ModelOf(chat, answer.ModelId), LessonGeneration.PromptVersion);
        Charge(asked);
        if (await SavedAsync(db, document, cancellationToken))
        {
            LogReady(documentId, texts.Count, (long)time.GetElapsedTime(started).TotalMilliseconds);
        }

        // False once it is flagged or waits for the check, both are saved then
        async Task<bool> PassesAsync(IReadOnlyList<string> checkedTexts, bool asked)
        {
            var verdict = await moderation.CheckAsync(document, chat, checkedTexts, default, cancellationToken);
            if (verdict.Failure is { } checkFailed)
            {
                // Only an outage is free, here the AI did answer
                if (checkFailed is ModerationUnreadableException)
                {
                    Charge(asked: true);
                }

                await WaitOrFailAsync(db, document, lesson, checkFailed, cancellationToken);
                return false;
            }

            if (verdict.Flagged)
            {
                await FailAsync(DocumentFailures.LessonInappropriate, asked);
                return false;
            }

            return true;
        }

        async Task FailAsync(DocumentFailure reason, bool asked)
        {
            Charge(asked);
            document.Fail(reason);
            lesson.Stop();
            await SavedAsync(db, document, cancellationToken);
        }

        void Charge(bool asked)
        {
            if (asked)
            {
                quota.Charge(document, documentId, lastRound + 1 ?? 0);
            }
        }
    }

    // Null if it fits into today. What the questions of started texts need is taken off first
    private static async Task<DateTime?> QuotaWaitAsync(
        ContentDbContext db, IGenerationQuota quota, Lesson lesson, CancellationToken cancellationToken)
    {
        var reserved = await db.Lessons.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(other => other.OwnerId == lesson.OwnerId && db.Documents.Any(document =>
                document.Id == other.DocumentId && document.Status == DocumentStatus.Analyzing))
            .SumAsync(other => other.Generations - 1, cancellationToken);
        var day = await quota.StateOfAsync(lesson.OwnerId, cancellationToken);
        var lessons = await quota.StateOfLessonsAsync(lesson.OwnerId, cancellationToken);
        return day.Allows(lesson.Generations, reserved) && lessons.Allows(lesson.Generations, reserved) ? null : day.ResetsAt;
    }

    private async Task WaitOrFailAsync(
        ContentDbContext db, Document document, Lesson lesson, Exception failure, CancellationToken cancellationToken)
    {
        // The user confirmed the topic already, so a stopped AI makes it wait instead of failing it
        if (failure is AiPausedException or AiBudgetExhaustedException)
        {
            LogStopped(document.Id, failure.GetType().Name);
        }
        else
        {
            AiOutage.Handle(document, AiAttempt.Lesson, failure, time.GetUtcNow().UtcDateTime, OutageDelays, logger);
        }

        lesson.Stop();
        await SavedAsync(db, document, cancellationToken);
    }

    private Task<bool> SavedAsync(ContentDbContext db, Document document, CancellationToken cancellationToken) =>
        WorkerSave.SaveAsync(db, document.Id, "learning text", logger, cancellationToken);

    [LoggerMessage(EventId = 33961, Level = LogLevel.Error, Message = "A round of learning texts failed ({Error}), the next starts in {Interval}")]
    private partial void LogRoundFailed(string error, TimeSpan interval);

    [LoggerMessage(EventId = 33962, Level = LogLevel.Information, Message = "Learning text {DocumentId} is written: {Sections} sections in {DurationMs} ms")]
    private partial void LogReady(Guid documentId, int sections, long durationMs);

    [LoggerMessage(EventId = 33963, Level = LogLevel.Warning, Message = "The AI answered no usable learning text {DocumentId} in {Attempts} attempts, it is marked as failed")]
    private partial void LogUnusable(Guid documentId, int attempts);

    [LoggerMessage(EventId = 33964, Level = LogLevel.Warning, Message = "Attempt {Attempt} of learning text {DocumentId} is refused ({Refusal}): {OutputTokens} output tokens, finish {FinishReason}")]
    private partial void LogRefused(Guid documentId, int attempt, LessonRefusal? refusal, long outputTokens, string? finishReason);

    [LoggerMessage(EventId = 33965, Level = LogLevel.Information, Message = "Learning text {DocumentId} needs {Generations} generations, more than are left today, it waits until {ResetsAt}")]
    private partial void LogWaitsForQuota(Guid documentId, int generations, DateTime resetsAt);

    [LoggerMessage(EventId = 33966, Level = LogLevel.Information, Message = "The AI is stopped for learning text {DocumentId} ({Reason}), it keeps waiting")]
    private partial void LogStopped(Guid documentId, string reason);
}