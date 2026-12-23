using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Content.Infrastructure;

// No query here mentions the owner: the filter of ServiceDbContext adds it to every one of them.
internal sealed class Demo(ContentDbContext db, IDocuments documents, ICurrentUser currentUser, TimeProvider time) : IDemo
{
    // The material is ours, the confirmation says so instead of a version of the user's wording.
    public const string Confirmation = "demo";

    public async Task<DemoState?> FindAsync(CancellationToken cancellationToken) =>
        await db.DemoGoals.AsNoTracking().FirstOrDefaultAsync(cancellationToken) is { } goal
            ? new DemoState(goal.LearningGoalId, goal.CreatedAt, await DocumentsAsync(goal.LearningGoalId, cancellationToken))
            : null;

    // One save, the row's key turns the second of two requests away
    public async Task<(bool Created, DemoState Demo)> CreateAsync(
        LearningGoalInfo learningGoal, DemoState? replaced, CancellationToken cancellationToken)
    {
        await db.RefuseDeletedGoalAsync(learningGoal.Id, cancellationToken);
        if (replaced is not null)
        {
            // Its documents go with their deleted goal
            await RemoveRowAsync(replaced, cancellationToken);
        }

        if (await FindAsync(cancellationToken) is { } existing)
        {
            return (false, existing);
        }

        var now = time.GetUtcNow().UtcDateTime;
        var pasted = DemoMaterial.Documents.Select((material, index) =>
        {
            var createdAt = now.AddTicks(index * 10);
            var document = Document.Paste(
                currentUser.Id, learningGoal.Id, material.Title, material.Text, createdAt, origin: DocumentOrigin.Demo);
            document.ConfirmMaterial(Confirmation, createdAt);
            return document;
        }).ToList();
        db.DemoGoals.Add(DemoGoal.Of(currentUser.Id, learningGoal.Id, now));
        db.Documents.AddRange(pasted);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            if (await FindAsync(cancellationToken) is { } other)
            {
                return (false, other);
            }

            throw;
        }

        return (true, new DemoState(learningGoal.Id, now, pasted));
    }

    // The row goes last, a delete that breaks off can be sent again
    public async Task<bool> DeleteAsync(CancellationToken cancellationToken)
    {
        if (await FindAsync(cancellationToken) is not { } demo)
        {
            return false;
        }

        foreach (var document in demo.Documents)
        {
            await documents.DeleteAsync(document.Id, deleteOwnCards: null, cancellationToken);
        }

        await RemoveRowAsync(demo, cancellationToken);
        return true;
    }

    // The time too, a new demo may be in the same goal by now
    private Task RemoveRowAsync(DemoState demo, CancellationToken cancellationToken) =>
        db.DemoGoals
            .Where(goal => goal.LearningGoalId == demo.LearningGoalId && goal.CreatedAt == demo.CreatedAt)
            .ExecuteDeleteAsync(cancellationToken);

    // Delete and create again, so of two resets at the same time the second fails on the row's key and gets the demo
    // of the first.
    public async Task<DemoState> ResetAsync(LearningGoalInfo learningGoal, CancellationToken cancellationToken)
    {
        await DeleteAsync(cancellationToken);
        db.ChangeTracker.Clear();
        return (await CreateAsync(learningGoal, replaced: null, cancellationToken)).Demo;
    }

    private async Task<IReadOnlyList<Document>> DocumentsAsync(Guid learningGoalId, CancellationToken cancellationToken) =>
        await db.Documents.AsNoTracking()
            .Where(document => document.Origin == DocumentOrigin.Demo && document.LearningGoalId == learningGoalId)
            .OrderBy(document => document.CreatedAt)
            .ToListAsync(cancellationToken);
}