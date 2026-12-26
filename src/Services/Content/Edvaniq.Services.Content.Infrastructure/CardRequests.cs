using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Content.Infrastructure;

// The owner filter adds the owner to every query here
internal sealed class CardRequests(
    ContentDbContext db,
    ITopicMaterial material,
    IAiSwitch aiSwitch,
    IAiBudget budget,
    IGenerationQuota quota,
    ICurrentUser currentUser,
    TimeProvider time) : ICardRequests
{
    public Task<CardRequest?> FindAsync(Guid topicId, CancellationToken cancellationToken) =>
        db.CardRequests.AsNoTracking().FirstOrDefaultAsync(request => request.TopicId == topicId, cancellationToken);

    public async Task<CardRequestOutcome> RequestAsync(Guid topicId, CancellationToken cancellationToken)
    {
        // Knowledge first, only it knows whether the topic is still the user's.
        if (await material.SectionsOrSubtopicsAsync(topicId, cancellationToken) is not { } named)
        {
            return new(CardRequestResult.TopicNotFound);
        }

        var stored = await LoadAsync(topicId, cancellationToken);
        if (stored is { Status: CardRequestStatus.Pending })
        {
            return new(CardRequestResult.Running, stored);
        }

        var ids = named.Select(item => item.SectionId).ToList();
        var own = await db.Sections.AsNoTracking()
            .Where(section => ids.Contains(section.Id))
            .Join(db.Documents.AsNoTracking(), section => section.DocumentId, document => document.Id,
                (section, document) => new { section.Id, section.DocumentId, section.Ordinal, document.CreatedAt, document.LearningGoalId, document.Origin })
            .ToListAsync(cancellationToken);
        if (own.Count == 0)
        {
            return new(CardRequestResult.NoMaterial);
        }

        if (!own.All(item => item.Origin == DocumentOrigin.Demo) && await RefusalAsync(cancellationToken) is { } refusal)
        {
            return new(refusal);
        }

        var ordered = own.OrderBy(item => item.CreatedAt).ThenBy(item => item.DocumentId).ThenBy(item => item.Ordinal).ToList();
        List<(Guid, Guid)> sections = [.. ordered.Select(item => (item.DocumentId, item.Id))];
        var now = time.GetUtcNow().UtcDateTime;
        if (stored is null)
        {
            stored = CardRequest.Create(currentUser.Id, topicId, ordered[0].LearningGoalId, sections, now);
            db.CardRequests.Add(stored);
        }
        else
        {
            stored.StartAgain(ordered[0].LearningGoalId, sections, now);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return new(CardRequestResult.Started, stored);
        }
        catch (DbUpdateException)
        {
            // The same click at the same moment: the other one's round stands.
            db.ChangeTracker.Clear();
            return await LoadAsync(topicId, cancellationToken) is { } other
                ? new(CardRequestResult.Running, other)
                : throw new InvalidOperationException("The card request was neither stored nor found.");
        }
    }

    private async Task<CardRequestResult?> RefusalAsync(CancellationToken cancellationToken) =>
        await aiSwitch.IsPausedAsync(cancellationToken) ? CardRequestResult.AiPaused
        : (await budget.StateAsync(cancellationToken)).Exhausted ? CardRequestResult.BudgetUsedUp
        : !(await quota.StateOfAsync(currentUser.Id, cancellationToken)).Allows(1) ? CardRequestResult.QuotaUsedUp
        : null;

    private Task<CardRequest?> LoadAsync(Guid topicId, CancellationToken cancellationToken) =>
        db.CardRequests.Include(request => request.Sections)
            .FirstOrDefaultAsync(request => request.TopicId == topicId, cancellationToken);
}