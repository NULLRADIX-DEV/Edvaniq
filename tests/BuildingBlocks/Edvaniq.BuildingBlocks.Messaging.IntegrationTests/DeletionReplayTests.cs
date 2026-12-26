using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.BuildingBlocks.Infrastructure.Deletions;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using MySql.Data.MySqlClient;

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

    // 1062 never goes away here, 1048 is no race at all
    [Theory]
    [InlineData(1062, 5)]
    [InlineData(1048, 1)]
    public async Task ErrorThatStays_StopsTheList(int number, int tries)
    {
        var (note, other) = (Guid.NewGuid(), Guid.NewGuid());
        using var scope = service!.Host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NotesDbContext>();
        db.Set<Note>().AddRange(new[] { note, other }.Select(id => new Note { Id = id, OwnerId = "alice" }));
        db.SaveChanges();
        db.ChangeTracker.Clear();
        var replay = (NoteReplay)scope.ServiceProvider.GetRequiredKeyedService<IDeletionReplay>("note");
        replay.AlsoAdd = new Note { Id = number == 1062 ? other : Guid.NewGuid(), OwnerId = number == 1062 ? "alice" : null! };

        var error = await Assert.ThrowsAsync<DbUpdateException>(
            () => replay.RepeatAsync([new DeletionEntry($"{note}", DeletedAt)], dryRun: false, TestContext.Current.CancellationToken));

        Assert.Equal(number, Assert.IsType<MySqlException>(error.InnerException).Number);
        Assert.Equal(tries, replay.Deletes);
        Assert.Equal(new[] { note, other }.Order(), Notes(db).Order());
    }

    // MySQL ends one of two transactions that wait for each other, the fifth try is the last
    [Theory]
    [InlineData(4, false)]
    [InlineData(4, true)]
    [InlineData(5, false)]
    public async Task Deadlock_StartsOver_UntilTheLastTry(int deadlocks, bool wrapped)
    {
        var (note, kept) = (Guid.NewGuid(), Guid.NewGuid());
        using var scope = service!.Host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NotesDbContext>();
        db.Set<Note>().AddRange(new[] { note, kept }.Select(id => new Note { Id = id, OwnerId = "alice" }));
        db.SaveChanges();
        db.ChangeTracker.Clear();
        var replay = (NoteReplay)scope.ServiceProvider.GetRequiredKeyedService<IDeletionReplay>("note");
        replay.Deadlocks = deadlocks;
        replay.Wrapped = wrapped;

        var error = await Record.ExceptionAsync(
            () => replay.RepeatAsync([new DeletionEntry($"{note}", DeletedAt)], dryRun: false, TestContext.Current.CancellationToken));

        Assert.Equal(deadlocks < 5 ? null : 1213, (error as MySqlException)?.Number);
        Assert.Equal(deadlocks < 5, error is null);
        Assert.Equal(5, replay.Deletes);
        Assert.Equal(deadlocks < 5 ? [kept] : new[] { note, kept }.Order(), Notes(db).Order());
    }

    private static List<Guid> Notes(NotesDbContext db) => db.Set<Note>().IgnoreQueryFilters().Select(note => note.Id).ToList();

    private sealed class NoteReplay(NotesDbContext db) : DeletionReplay(db)
    {
        public List<string> NotFound { get; } = [];

        public Note? AlsoAdd { get; set; }

        public int Deadlocks { get; set; }

        public bool Wrapped { get; set; }

        public int Deletes { get; private set; }

        protected override IEnumerable<RememberedDeletion> Remembered() => [];

        protected override IEnumerable<RestoredRow> Find(IReadOnlyCollection<Guid> ids) =>
            db.Set<Note>().IgnoreQueryFilters().Where(note => ids.Contains(note.Id))
                .Select(note => new RestoredRow(note.OwnerId, note.Id)).ToList();

        protected override Task NothingFoundAsync(IReadOnlyList<DeletionEntry> entries, CancellationToken cancellationToken)
        {
            NotFound.AddRange(entries.Select(entry => entry.Key));
            return Task.CompletedTask;
        }

        protected override async Task DeleteAsync(string ownerId, Guid id, DeletionEntry entry, CancellationToken cancellationToken)
        {
            Deletes++;
            db.Set<Note>().Remove(await db.Set<Note>().IgnoreQueryFilters().SingleAsync(note => note.Id == id, cancellationToken));
            if (AlsoAdd is { } extra)
            {
                db.Set<Note>().Add(extra);
            }

            if (Deletes <= Deadlocks)
            {
                try
                {
                    await db.Database.ExecuteSqlRawAsync("SIGNAL SQLSTATE '40001' SET MYSQL_ERRNO = 1213", cancellationToken);
                }
                catch (MySqlException exception) when (Wrapped)
                {
                    throw new InvalidOperationException("Fatal error encountered during data read", exception);
                }
            }
        }
    }
}