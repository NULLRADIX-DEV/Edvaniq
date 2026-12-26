using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Contracts;
using Edvaniq.Services.Content.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Content.Infrastructure;

// The owner filter of ServiceDbContext limits every query to the caller's outlines.
internal sealed class TopicOutlines(
    ContentDbContext db,
    ICurrentUser currentUser,
    ITestDoubleCaller testDouble,
    IEventOutbox outbox,
    IAiSwitch aiSwitch,
    IAiBudget budget,
    TimeProvider time) : ITopicOutlines
{
    private const int MaxConfirmAttempts = 2;

    public async Task<OutlineView?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        await ViewAsync(await db.TopicOutlines.AsNoTracking().SingleOrDefaultAsync(outline => outline.Id == id, cancellationToken), cancellationToken);

    public async Task<OutlineView?> NewestAsync(Guid learningGoalId, CancellationToken cancellationToken) =>
        await ViewAsync(
            await db.TopicOutlines.AsNoTracking()
                .Where(outline => outline.LearningGoalId == learningGoalId)
                .OrderByDescending(outline => outline.CreatedAt)
                .ThenBy(outline => outline.Id)
                .FirstOrDefaultAsync(cancellationToken),
            cancellationToken);

    public async Task<TopicOutline> RequestAsync(
        Guid learningGoalId, string subject, string? goal, int weeks, bool direct, CancellationToken cancellationToken)
    {
        await db.RefuseDeletedGoalAsync(learningGoalId, cancellationToken);

        // One AI job per user at a time, a new request while one waits gets that one back
        if (await db.TopicOutlines.AsNoTracking().FirstOrDefaultAsync(item => item.Status == OutlineStatus.Pending, cancellationToken) is { } waiting)
        {
            return waiting;
        }

        var outline = TopicOutline.Request(
            currentUser.Id, learningGoalId, subject, goal, weeks, testDouble.UsesTestDouble, time.GetUtcNow().UtcDateTime, direct);
        db.TopicOutlines.Add(outline);
        await db.SaveChangesAsync(cancellationToken);
        return outline;
    }

    public async Task<(OutlineConfirmResult Result, OutlineView? Outline)> ConfirmAsync(
        Guid id, IReadOnlyList<OutlineTopic> topics, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var outline = await db.TopicOutlines.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
            if (outline is null)
            {
                return (OutlineConfirmResult.NotFound, null);
            }

            if (outline.ConfirmedAt is not null)
            {
                return await RepeatedAsync(outline, topics, cancellationToken);
            }

            if (outline.Status != OutlineStatus.Ready || outline.AreasJson is not null)
            {
                return (OutlineConfirmResult.NotReady, null);
            }

            await db.RefuseDeletedGoalAsync(outline.LearningGoalId, cancellationToken);
            var confirmed = await db.Lessons.AsNoTracking()
                .Where(lesson => lesson.LearningGoalId == outline.LearningGoalId)
                .Select(lesson => (Guid?)lesson.OutlineId)
                .FirstOrDefaultAsync(cancellationToken);
            if (confirmed == id)
            {
                // Another request confirmed it since the read above, only the database knows with which topics
                return await db.TopicOutlines.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken) is { } saved
                    ? await RepeatedAsync(saved, topics, cancellationToken)
                    : (OutlineConfirmResult.NotFound, null);
            }

            if (confirmed is not null)
            {
                return (OutlineConfirmResult.GoalHasLessons, null);
            }

            Confirm(db, outbox, outline, topics, time.GetUtcNow().UtcDateTime);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return (OutlineConfirmResult.Confirmed, await ViewAsync(outline, cancellationToken));
            }
            // Two at once: the index on the places lets one through, the other looks again
            catch (DbUpdateException) when (attempt < MaxConfirmAttempts)
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    private async Task<(OutlineConfirmResult Result, OutlineView? Outline)> RepeatedAsync(
        TopicOutline confirmed, IReadOnlyList<OutlineTopic> topics, CancellationToken cancellationToken) =>
        confirmed.IsConfirmedWith(topics)
            ? (OutlineConfirmResult.Confirmed, await ViewAsync(confirmed, cancellationToken))
            : (OutlineConfirmResult.AlreadyConfirmed, null);

    // The topics go out now, the texts fill the announced sections later
    internal static void Confirm(
        ContentDbContext db, IEventOutbox outbox, TopicOutline outline, IReadOnlyList<OutlineTopic> topics, DateTime now)
    {
        outline.Confirm(topics, now);
        foreach (var (topic, position) in topics.Select((topic, position) => (topic, position)))
        {
            var document = Document.Paste(
                outline.OwnerId, outline.LearningGoalId, topic.Name, "", now.AddTicks(position * 10), outline.UsesTestDouble, DocumentOrigin.Synthetic);
            var lesson = Lesson.For(outline, position, topic, document);
            db.Documents.Add(document);
            db.Lessons.Add(lesson);
            outbox.Add(new DocumentAnalyzed(outline.OwnerId, document.Id, SuggestionsOf(topic, lesson.Sections()), outline.LearningGoalId));
        }
    }

    private static IReadOnlyList<TopicSuggestion> SuggestionsOf(OutlineTopic topic, IReadOnlyList<LessonSection> sections) =>
        topic.Subtopics.Count == 0
            ? [new(topic.Name, null, [sections[0].SectionId])]
            : [new(topic.Name, null, []), .. sections.Select(section => new TopicSuggestion(section.Name, 0, [section.SectionId]))];

    private async Task<OutlineView?> ViewAsync(TopicOutline? outline, CancellationToken cancellationToken)
    {
        if (outline is null || outline.ConfirmedAt is null)
        {
            return outline is null ? null : new OutlineView(outline, []);
        }

        var lessons = await db.Lessons.AsNoTracking()
            .Where(lesson => lesson.OutlineId == outline.Id)
            .Join(db.Documents.AsNoTracking(), lesson => lesson.DocumentId, document => document.Id, (lesson, document) => new
            {
                lesson.Position, lesson.StartedAt, document.Id, document.Status, document.FailureCode, document.FailureReason,
                document.NextAttemptAt, document.AiOutages,
            })
            .ToListAsync(cancellationToken);

        // The test double goes on while the real AI stands still
        var stopped = !outline.UsesTestDouble
            && lessons.Any(lesson => lesson.Status == DocumentStatus.Uploaded)
            && (await aiSwitch.IsPausedAsync(cancellationToken) || (await budget.StateAsync(cancellationToken)).Exhausted);
        var now = time.GetUtcNow().UtcDateTime;
        return new OutlineView(outline, [.. lessons.Select(lesson =>
        {
            var waits = lesson.Status == DocumentStatus.Uploaded;
            var writing = waits && lesson.StartedAt is not null;
            return new LessonState(
                lesson.Position, lesson.Id, lesson.Status, lesson.FailureCode, lesson.FailureReason, writing,
                waits && !writing ? LessonState.WaitOf(lesson.NextAttemptAt, lesson.AiOutages, stopped, now) : null);
        })]);
    }
}