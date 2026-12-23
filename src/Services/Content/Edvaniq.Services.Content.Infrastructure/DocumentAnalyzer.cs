using Edvaniq.BuildingBlocks.AI;
using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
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

// Runs in the worker after the splitter and asks the AI for the topics of every document in analysis. DocumentAnalyzed
// and the time of the analysis go out in the same save, so a document is reported exactly once: a worker that stops
// before leaves it for the next round, and a second worker on the same document fails on the time the first one set.
// The document stays in analysis, QuestionPools makes it ready once Knowledge has given the topics their ids.
public sealed class DocumentAnalyzer(
    IServiceScopeFactory scopes,
    IChatClient ai,
    TestDoubleAi testDouble,
    IOptions<AnalysisOptions> options,
    AiAnswers answers,
    IModeration moderation,
    TimeProvider time,
    ILogger<DocumentAnalyzer> logger) : BackgroundService
{
    // Documents per round. A full round means more are waiting, the next one starts without a pause.
    public int Batch { get; set; } = 10;

    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

    // How long the AI may take for one document. A provider that hangs fails the document instead of the worker.
    public TimeSpan AiTimeout { get; set; } = options.Value.AiTimeout;

    // How long a document waits after each outage of the AI, the worker goes on with the others meanwhile.
    public IReadOnlyList<TimeSpan> OutageDelays { get; set; } = Document.OutageDelays;

    // How much material goes into one call for the topics, a longer document is asked in parts.
    public int BatchCharacters { get; set; } = options.Value.TopicBatchCharacters;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                try
                {
                    if (await AnalyzeWaitingAsync(stoppingToken) == Batch)
                    {
                        continue;
                    }
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    ContentLog.AnalysisRoundFailed(logger, exception, Interval);
                }

                await Task.Delay(Interval, time, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    // Returns how many documents it took on.
    public async Task<int> AnalyzeWaitingAsync(CancellationToken cancellationToken)
    {
        var waiting = await WaitingAsync(cancellationToken);
        foreach (var id in waiting)
        {
            await AnalyzeAsync(id, cancellationToken);
        }

        return waiting.Count;
    }

    // The documents in analysis of all users whose topics are still to come, the users taking turns (FairOrder), each
    // oldest first. One postponed after an outage only counts once it's due, and then from that time on. The oldest of
    // every user comes from its own query, so nobody waits behind the cap of another user's many documents.
    public async Task<IReadOnlyList<Guid>> WaitingAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        using var scope = scopes.CreateScope();
        var due = scope.ServiceProvider.GetRequiredService<ContentDbContext>().Documents
            .IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(document => document.Status == DocumentStatus.Analyzing && document.AnalyzedAt == null)
            .Where(document => document.NextAttemptAt == null || document.NextAttemptAt <= now);
        var oldest = await due
            .Where(document => (document.NextAttemptAt ?? document.CreatedAt) == due
                .Where(other => other.OwnerId == document.OwnerId)
                .Min(other => other.NextAttemptAt ?? other.CreatedAt))
            .Select(document => new WaitingDocument(document.Id, document.OwnerId, document.NextAttemptAt ?? document.CreatedAt))
            .ToListAsync(cancellationToken);
        var rest = await due
            .OrderBy(document => document.NextAttemptAt ?? document.CreatedAt)
            .Select(document => new WaitingDocument(document.Id, document.OwnerId, document.NextAttemptAt ?? document.CreatedAt))
            .Take(FairOrder.MaxCandidates)
            .ToListAsync(cancellationToken);
        return FairOrder.Of([.. oldest, .. rest], Batch);
    }

    public async Task AnalyzeAsync(Guid documentId, CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ContentDbContext>();
        var document = await db.Documents.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .SingleOrDefaultAsync(item => item.Id == documentId, cancellationToken);
        if (document is not { Status: DocumentStatus.Analyzing, AnalyzedAt: null } || document.NextAttemptAt > time.GetUtcNow().UtcDateTime)
        {
            return;
        }

        var sections = await db.Sections.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(section => section.DocumentId == documentId)
            .OrderBy(section => section.Ordinal)
            .ToListAsync(cancellationToken);

        // The material is checked before any of it goes to the AI for topics (#298). A check that fails holds the document
        // back like an outage of the AI, nothing goes on unchecked.
        var verdict = await moderation.CheckMaterialAsync(
            document,
            ContentAi.For(document, ai, testDouble),
            [.. sections.Select(section => document.Text.Substring(section.Start, section.Length))],
            cancellationToken);
        if (verdict.Flagged || verdict.Failure is not null)
        {
            if (verdict.Failure is { } failed)
            {
                AiOutage.Handle(document, AiAttempt.Moderation, failed, time.GetUtcNow().UtcDateTime, OutageDelays, logger);
            }
            else
            {
                document.Reject(ModerationCheck.FailureOf(verdict.Codes), verdict.HumanReviewPossible);
            }

            await WorkerSave.SaveAsync(db, documentId, "analysis", logger, cancellationToken);
            return;
        }

        var profile = await GoalContext.ProfileOfAsync(document, scope.ServiceProvider.GetRequiredService<IGoalProfiles>(), logger, cancellationToken);
        if (profile is null)
        {
            await WorkerSave.SaveAsync(db, documentId, "analysis", logger, cancellationToken);
            return;
        }

        // The AI call comes before the one save, nothing holds the database meanwhile.
        var answer = await TopicsAsync(document, profile, sections, cancellationToken);
        if (answer.Value is { } topics)
        {
            // The topics with their terms are checked before anything of them goes out (#298).
            var checkedTopics = await moderation.CheckAsync(
                document,
                ContentAi.For(document, ai, testDouble),
                [.. topics.Select(topic => string.Join('\n', [topic.Name, .. (topic.Terms ?? []).Select(term => $"{term.Term}: {term.Definition}")]))],
                default,
                cancellationToken);
            if (checkedTopics.Failure is { } checkFailed)
            {
                AiOutage.Handle(document, AiAttempt.Moderation, checkFailed, time.GetUtcNow().UtcDateTime, OutageDelays, logger);
            }
            else if (checkedTopics.Flagged)
            {
                document.Reject(DocumentFailures.AiOutputRejected, checkedTopics.HumanReviewPossible);
            }
            else
            {
                document.ReportTopics(time.GetUtcNow().UtcDateTime);
                scope.ServiceProvider.GetRequiredService<IEventOutbox>().Add(new DocumentAnalyzed(document.OwnerId, document.Id, topics, document.LearningGoalId));
            }
        }
        else if (answer.Failure is { } failure)
        {
            AiOutage.Handle(document, AiAttempt.Topics, failure, time.GetUtcNow().UtcDateTime, OutageDelays, logger);
        }
        else
        {
            document.Fail(DocumentFailures.AnalysisFailed);
        }

        await WorkerSave.SaveAsync(db, documentId, "analysis", logger, cancellationToken);
    }

    // The topics of the document, asked part by part for a long one (TopicBatches) and merged into one list
    // (TopicMerge). The first part that fails or gives no usable answer ends it, a retry starts over. Every attempt goes
    // into the cost log.
    private async Task<StructuredAnswer<IReadOnlyList<TopicSuggestion>>> TopicsAsync(
        Document document, LearnerProfile profile, IReadOnlyList<Section> sections, CancellationToken cancellationToken)
    {
        var chat = ContentAi.For(document, ai, testDouble);
        IReadOnlyList<int> lengths = [.. sections.Select(section => section.Length)];
        var batches = TopicBatches.Of(lengths, BatchCharacters);
        var quotas = TopicBatches.Quotas([.. batches.Select(batch => lengths.Take(batch).Sum())], TopicAnalysis.MaxTopics);
        IReadOnlyList<Guid> order = [.. sections.Select(section => section.Id)];
        var parts = new List<IReadOnlyList<TopicSuggestion>>();
        StructuredAnswer<IReadOnlyList<TopicSuggestion>>? answer = null;
        foreach (var batch in batches)
        {
            // A later part sees the topics so far, as the merge of the parts before puts them.
            IReadOnlyList<TopicSuggestion> topicsBefore = parts.Count == 0 ? [] : TopicMerge.Merge(parts, quotas, order);
            answer = await PartAsync(document, profile, topicsBefore, chat, sections.Take(batch).ToList(), cancellationToken);
            if (answer.Value is not { } part)
            {
                return answer;
            }

            parts.Add(part);
        }

        if (answer is null)
        {
            return new StructuredAnswer<IReadOnlyList<TopicSuggestion>>(null, 0, new UsageDetails(), null, null, []);
        }

        return parts.Count == 1 ? answer : answer with { Value = TopicMerge.Merge(parts, quotas, order) };
    }

    private async Task<StructuredAnswer<IReadOnlyList<TopicSuggestion>>> PartAsync(
        Document document,
        LearnerProfile profile,
        IReadOnlyList<TopicSuggestion> topicsBefore,
        IChatClient chat,
        IReadOnlyList<Section> sections,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<Guid> ids = [.. sections.Select(section => section.Id)];
        IReadOnlyList<string> texts = [.. sections.Select(section => document.Text.Substring(section.Start, section.Length))];
        var answer = await answers.AskAsync(
            document,
            AiAttempt.Topics,
            TopicAnalysis.PromptVersion,
            new AiReference(),
            chat,
            [
                new ChatMessage(ChatRole.System, TopicAnalysis.System(profile, topicsBefore)),
                new ChatMessage(ChatRole.User, TopicAnalysis.User(texts)),
            ],
            text => TopicAnalysis.Read(text, ids, texts),
            new StructuredRequest(AiTimeout, ContentAi.TopicsFormat),
            cancellationToken);
        if (answer is { Value: null, Failure: null })
        {
            ContentLog.AnalysisAnswerUnusable(logger, document.Id, answer.Attempts);
        }

        return answer;
    }
}