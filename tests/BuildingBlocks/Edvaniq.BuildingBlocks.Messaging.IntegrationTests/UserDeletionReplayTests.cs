using System.Data.Common;

using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

using MySql.Data.MySqlClient;

namespace Edvaniq.BuildingBlocks.Messaging.IntegrationTests;

// The list of deletions and a UserDeleted event can hit the same user at once
public sealed class UserDeletionReplayTests(MySqlTestServer mysql) : IAsyncLifetime
{
    private static readonly DateTime DeletedAt = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

    private readonly Meanwhile meanwhile = new();
    private TestService<NotesDbContext>? service;

    public async ValueTask InitializeAsync() =>
        service = TestService<NotesDbContext>.Create(
            "notes",
            await mysql.CreateDatabaseAsync("userreplay"),
            configure: services => services
                .AddUserDeletion<NotesDbContext, CountedDeletion>()
                .ConfigureDbContext<NotesDbContext>(options => options.AddInterceptors(meanwhile)));

    public async ValueTask DisposeAsync() => await service!.DisposeAsync();

    // Only the marker is there already, the rows came back later
    [Fact]
    public async Task MarkerWrittenMeanwhile_UserStillGoes()
    {
        string[] back = [NewUser("alice"), NewUser("bob")];
        var kept = NewUser("erin");
        AddNotes([.. back, kept]);
        meanwhile.Other = () => Remember(back);

        await RepeatAsync(back, deleted: 2);

        Assert.Equal([kept], Owners());
        Assert.Equal(back.Select(DeletedUser.HashOf).Order(), Remembered());
    }

    // What the handler does, rows and marker in one save
    [Fact]
    public async Task UserDeletedMeanwhile_DoesNotStopTheList()
    {
        string[] back = [NewUser("alice"), NewUser("bob")];
        var kept = NewUser("erin");
        AddNotes([.. back, kept]);
        meanwhile.Other = () => Delete(back);

        await RepeatAsync(back, deleted: 2);

        Assert.Equal([kept], Owners());
        Assert.Equal(back.Select(DeletedUser.HashOf).Order(), Remembered());
    }

    // The rows go in several batches, the first one already finds nothing
    [Fact]
    public async Task UserWithManyRowsDeletedMeanwhile_DoesNotStopTheList()
    {
        var (alice, kept) = (NewUser("alice"), NewUser("erin"));
        AddNotes([.. Enumerable.Repeat(alice, 50), kept]);
        meanwhile.Other = () => Delete([alice]);

        await RepeatAsync([alice], deleted: 1);

        Assert.Equal([kept], Owners());
        Assert.Equal([DeletedUser.HashOf(alice)], Remembered());
    }

    // The rows are loaded, then the event takes them before the look at the marker
    [Fact]
    public async Task UserDeletedBeforeTheMarkerCheck_DoesNotStopTheList()
    {
        string[] back = [NewUser("alice"), NewUser("bob")];
        var kept = NewUser("erin");
        AddNotes([.. back, kept]);
        meanwhile.AtMarkerCheck = true;
        meanwhile.Other = () => Delete(back);

        await RepeatAsync(back, deleted: 2);

        Assert.Equal([kept], Owners());
        Assert.Equal(back.Select(DeletedUser.HashOf).Order(), Remembered());
    }

    // Nothing came back, the list only remembers the users
    [Fact]
    public async Task UserWithoutDataDeletedMeanwhile_DoesNotStopTheList()
    {
        string[] gone = [NewUser("alice"), NewUser("bob")];
        meanwhile.Other = () => Delete(gone[..1]);

        await RepeatAsync(gone, deleted: 0);

        Assert.Equal(gone.Select(DeletedUser.HashOf).Order(), Remembered());
    }

    // 1062 never goes away here, 1048 is no race at all
    [Theory]
    [InlineData(1062, 5)]
    [InlineData(1048, 1)]
    public async Task ErrorThatStays_StopsTheList(int number, int tries)
    {
        var (alice, kept) = (NewUser("alice"), NewUser("erin"));
        AddNotes([alice, kept]);
        var taken = service!.Query(db => db.Notes.IgnoreQueryFilters().Single(note => note.OwnerId == kept).Id);
        using var scope = service.Scope();
        var deletion = (CountedDeletion)scope.ServiceProvider.GetRequiredService<IUserDeletion>();
        deletion.Also = db => db.Notes.Add(number == 1062
            ? new Note { Id = taken, OwnerId = kept }
            : new Note { Id = Guid.NewGuid(), OwnerId = null! });
        var replay = scope.ServiceProvider.GetRequiredKeyedService<IDeletionReplay>(DatabaseExtensions.DeletedUsersKind);

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => replay.RepeatAsync(
            [new DeletionEntry(DeletedUser.HashOf(alice), DeletedAt)], dryRun: false, TestContext.Current.CancellationToken));

        Assert.Equal(number, Assert.IsType<MySqlException>(error.InnerException).Number);
        Assert.Equal(tries, deletion.Deletes);
        Assert.Equal([alice, kept], Owners());
        Assert.Empty(Remembered());
    }

    // MySQL ends one of two transactions that wait for each other
    [Fact]
    public async Task Deadlock_StartsOver()
    {
        var (alice, kept) = (NewUser("alice"), NewUser("erin"));
        AddNotes([alice, kept]);
        using var scope = service!.Scope();
        var deletion = (CountedDeletion)scope.ServiceProvider.GetRequiredService<IUserDeletion>();
        deletion.Also = db =>
        {
            if (deletion.Deletes == 1)
            {
                db.Database.ExecuteSqlRaw("SIGNAL SQLSTATE '40001' SET MYSQL_ERRNO = 1213");
            }
        };
        var replay = scope.ServiceProvider.GetRequiredKeyedService<IDeletionReplay>(DatabaseExtensions.DeletedUsersKind);

        await replay.RepeatAsync([new DeletionEntry(DeletedUser.HashOf(alice), DeletedAt)], dryRun: false, TestContext.Current.CancellationToken);

        Assert.Equal(2, deletion.Deletes);
        Assert.Equal([kept], Owners());
        Assert.Equal([DeletedUser.HashOf(alice)], Remembered());
    }

    // A row that is never there
    [Fact]
    public async Task ConflictThatStays_StopsTheList()
    {
        var alice = NewUser("alice");
        AddNotes([alice]);
        using var scope = service!.Scope();
        var deletion = (CountedDeletion)scope.ServiceProvider.GetRequiredService<IUserDeletion>();
        deletion.Also = db => db.Notes.Remove(new Note { Id = Guid.NewGuid(), OwnerId = alice });
        var replay = scope.ServiceProvider.GetRequiredKeyedService<IDeletionReplay>(DatabaseExtensions.DeletedUsersKind);

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => replay.RepeatAsync(
            [new DeletionEntry(DeletedUser.HashOf(alice), DeletedAt)], dryRun: false, TestContext.Current.CancellationToken));

        Assert.Equal(5, deletion.Deletes);
        Assert.Equal([alice], Owners());
        Assert.Empty(Remembered());
    }

    private async Task RepeatAsync(string[] users, int deleted)
    {
        var list = DeletionLists.Of([.. users.Select(user => ("user", DeletedUser.HashOf(user), DeletedAt, (bool?)null))]);
        var before = Owners();

        Assert.Equal(
            [$"user: {users.Length} listed, {deleted} to delete, 0 without a choice"],
            await DeletionLists.RepeatAsync(service!.Host.Services, list, dryRun: true));
        Assert.False(meanwhile.Done);
        Assert.Equal(before, Owners());
        Assert.Empty(Remembered());

        var (exitCode, output, _) = await DeletionLists.RunAsync(service.Host.Services, list, "repeat");
        Assert.True(exitCode == 0, service.Logs);
        Assert.Equal($"user: {users.Length} listed, {deleted} deleted, 0 without a choice", output.Trim());
        Assert.True(meanwhile.Done);
    }

    private static string NewUser(string name) => $"{name}-{Guid.NewGuid():N}";

    private void AddNotes(string[] users) =>
        service!.Save((db, _) => db.Notes.AddRange(users.Select(user => new Note { Id = Guid.NewGuid(), OwnerId = user })));

    private void Remember(string[] users) =>
        service!.Save((db, _) => db.Set<DeletedUser>().AddRange(users.Select(user => DeletedUser.Of(user, DeletedAt))));

    private void Delete(string[] users)
    {
        foreach (var user in users)
        {
            using var scope = service!.Scope();
            scope.ServiceProvider.GetRequiredService<IUserDataRemover>().RemoveAll(user);
            scope.ServiceProvider.GetRequiredService<NotesDbContext>().SaveChanges();
        }
    }

    private List<string> Owners() =>
        service!.Query(db => db.Notes.IgnoreQueryFilters().Select(note => note.OwnerId).OrderBy(owner => owner).ToList());

    private List<string> Remembered() =>
        service!.Query(db => db.Set<DeletedUser>().Select(user => user.Hash).AsEnumerable().Order().ToList());

    private sealed class CountedDeletion(NotesDbContext db, IUserDataRemover userData) : IUserDeletion
    {
        public Action<NotesDbContext>? Also { get; set; }

        public int Deletes { get; private set; }

        public Task DeleteAsync(string userId, CancellationToken cancellationToken)
        {
            Deletes++;
            userData.RemoveAll(userId);
            Also?.Invoke(db);
            return Task.CompletedTask;
        }
    }

    // Runs once, right before the first marker is saved or looked up
    private sealed class Meanwhile : ISaveChangesInterceptor, IDbCommandInterceptor
    {
        public Action? Other { get; set; }

        public bool AtMarkerCheck { get; set; }

        public bool Done { get; private set; }

        public InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            if (!AtMarkerCheck && eventData.Context!.ChangeTracker.Entries<DeletedUser>().Any())
            {
                Run();
            }

            return result;
        }

        public InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            if (AtMarkerCheck && command.CommandText.Contains($"FROM `{MessagingModel.DeletedUsersTable}`", StringComparison.Ordinal)
                && command.CommandText.Contains("WHERE", StringComparison.Ordinal))
            {
                Run();
            }

            return result;
        }

        private void Run()
        {
            if (!Done && Other is { } other)
            {
                Done = true;
                other();
            }
        }
    }
}