using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Knowledge.Application;
using Edvaniq.Services.Knowledge.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Knowledge.Infrastructure;

// Consumers have no current user, so the queries drop the owner filter and name the owner.
internal sealed class DeletedDocuments(KnowledgeDbContext db) : IDeletedDocuments
{
    public Task<bool> IsDeletedAsync(string ownerId, Guid documentId, CancellationToken cancellationToken) =>
        db.DeletedDocuments.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .AnyAsync(document => document.OwnerId == ownerId && document.DocumentId == documentId, cancellationToken);

    public async Task<IReadOnlyList<Topic>> RemoveAsync(
        string ownerId, Guid documentId, bool? deleteOwnCards, DateTime deletedAt, CancellationToken cancellationToken)
    {
        if (await IsDeletedAsync(ownerId, documentId, cancellationToken))
        {
            return [];
        }

        db.DeletedDocuments.Add(DeletedDocument.Of(ownerId, documentId, deletedAt, deleteOwnCards));
        var sections = await db.TopicSections.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(section => section.OwnerId == ownerId && section.DocumentId == documentId)
            .ToListAsync(cancellationToken);
        db.TopicSections.RemoveRange(sections);
        db.KeyTerms.RemoveRange(await db.KeyTerms.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(term => term.OwnerId == ownerId && term.DocumentId == documentId)
            .ToListAsync(cancellationToken));

        var gone = await GoneWithAsync(ownerId, documentId, sections.Select(section => section.TopicId).ToHashSet(), db.Topics, cancellationToken);
        db.Topics.RemoveRange(gone);
        return gone;
    }

    public async Task<IReadOnlyList<RemovedTopic>> PreviewAsync(string ownerId, Guid documentId, CancellationToken cancellationToken)
    {
        var touched = await db.TopicSections.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(section => section.OwnerId == ownerId && section.DocumentId == documentId)
            .Select(section => section.TopicId)
            .Distinct()
            .ToListAsync(cancellationToken);
        var gone = await GoneWithAsync(ownerId, documentId, touched.ToHashSet(), db.Topics.AsNoTracking(), cancellationToken);

        // A hidden parent can stay while its subtopic goes
        var parentIds = gone.Select(topic => topic.ParentId).OfType<Guid>().Distinct().ToList();
        var parents = await db.Topics.IgnoreQueryFilters([ServiceDbContext.OwnerFilter]).AsNoTracking()
            .Where(topic => topic.OwnerId == ownerId && parentIds.Contains(topic.Id))
            .ToDictionaryAsync(topic => topic.Id, cancellationToken);
        return [.. gone
            .OrderBy(topic => topic.CreatedAt)
            .ThenBy(topic => topic.Position)
            .ThenBy(topic => topic.Name, StringComparer.Ordinal)
            .Select(topic => new RemovedTopic(
                topic.Id, topic.ParentId, topic.Name, topic.IsHiddenUnder(topic.ParentId is { } parent ? parents.GetValueOrDefault(parent) : null)))];
    }

    // One rule for the deletion and its preview. touched are the topics with sections of the document.
    private async Task<IReadOnlyList<Topic>> GoneWithAsync(
        string ownerId, Guid documentId, HashSet<Guid> touched, IQueryable<Topic> source, CancellationToken cancellationToken)
    {
        // The topics in question, and every subtopic of them, since a subtopic that stays keeps its parent.
        var candidates = await source.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(topic => topic.OwnerId == ownerId && (topic.DocumentId == documentId || touched.Contains(topic.Id)))
            .ToListAsync(cancellationToken);
        var candidateIds = candidates.Select(topic => topic.Id).ToList();
        var children = await source.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
            .Where(topic => topic.OwnerId == ownerId && topic.ParentId != null && candidateIds.Contains(topic.ParentId.Value))
            .ToListAsync(cancellationToken);
        var topics = candidates.Concat(children).DistinctBy(topic => topic.Id).ToList();
        var ids = topics.Select(topic => topic.Id).ToList();
        var withOtherSections = (await db.TopicSections.IgnoreQueryFilters([ServiceDbContext.OwnerFilter])
                .Where(section => section.OwnerId == ownerId && section.DocumentId != documentId && ids.Contains(section.TopicId))
                .Select(section => section.TopicId)
                .Distinct()
                .ToListAsync(cancellationToken))
            .ToHashSet();

        var removed = DocumentRemoval.TopicsToRemove(documentId, topics, touched, withOtherSections);
        return [.. topics.Where(topic => removed.Contains(topic.Id))];
    }
}