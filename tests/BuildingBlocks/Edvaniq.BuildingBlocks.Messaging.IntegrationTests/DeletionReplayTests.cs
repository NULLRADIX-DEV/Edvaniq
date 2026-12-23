using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.BuildingBlocks.Infrastructure.Deletions;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.BuildingBlocks.Messaging.IntegrationTests;

// #546: what every service gets from the shared part. Their own tests cover what they delete.
public sealed class DeletionReplayTests(MySqlTestServer mysql) : IAsyncLifetime
{
    private static readonly DateTime DeletedAt = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

    private TestService<NotesDbContext>? service;

    public async ValueTask InitializeAsync() =>
        service = TestService<NotesDbContext>.Create(
            "notes",
            await mysql.CreateDatabaseAsync("replay"),
            configure: services => services.AddDeletionReplay<NoteReplay>("note"));

    public async ValueTask DisposeAsync() => await service!.DisposeAsync();

    // More ids than fit into one query, only two of them are back.
    [Fact]
    public async Task OnlyRowsThatAreBack_AreDeleted_TheRestIsReportedAsNotFound()
    {
        var (first, last, kept) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        using var scope = service!.Host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NotesDbContext>();
        db.Set<Note>().AddRange(new[] { first, last, kept }.Select(id => new Note { Id = id, OwnerId = "alice" }));
        db.SaveChanges();
        var gone = Enumerable.Range(0, 450).Select(_ => Guid.NewGuid()).ToList();
        List<DeletionEntry> entries = [.. gone.Prepend(first).Append(last).Select(id => new DeletionEntry($"{id}", DeletedAt))];
        var replay = (NoteReplay)scope.ServiceProvider.GetRequiredKeyedService<IDeletionReplay>("note");

        var planned = await replay.RepeatAsync(entries, dryRun: true, TestContext.Current.CancellationToken);
        Assert.Empty(replay.NotFound);
        Assert.Equal(3, Notes(db).Count);
        var done = await replay.RepeatAsync(entries, dryRun: false, TestContext.Current.CancellationToken);

        Assert.Equal(new DeletionCounts(2), planned);
        Assert.Equal(new DeletionCounts(2), done);
        Assert.Equal([kept], Notes(db));
        Assert.Equal(gone.Select(id => $"{id}"), replay.NotFound);
    }

    private static List<Guid> Notes(NotesDbContext db) => db.Set<Note>().IgnoreQueryFilters().Select(note => note.Id).ToList();

    private sealed class NoteReplay(NotesDbContext db) : DeletionReplay(db)
    {
        public List<string> NotFound { get; } = [];

        protected override IEnumerable<RememberedDeletion> Remembered() => [];

        protected override IEnumerable<RestoredRow> Find(IReadOnlyCollection<Guid> ids) =>
            db.Set<Note>().IgnoreQueryFilters().Where(note => ids.Contains(note.Id))
                .Select(note => new RestoredRow(note.OwnerId, note.Id)).ToList();

        protected override Task NothingFoundAsync(IReadOnlyList<DeletionEntry> entries, CancellationToken cancellationToken)
        {
            NotFound.AddRange(entries.Select(entry => entry.Key));
            return Task.CompletedTask;
        }

        protected override async Task DeleteAsync(string ownerId, Guid id, DeletionEntry entry, CancellationToken cancellationToken) =>
            db.Set<Note>().Remove(await db.Set<Note>().IgnoreQueryFilters().SingleAsync(note => note.Id == id, cancellationToken));
    }
}