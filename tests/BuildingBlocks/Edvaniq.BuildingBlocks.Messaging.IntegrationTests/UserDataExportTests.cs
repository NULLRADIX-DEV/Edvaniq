using System.IO.Compression;

using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.BuildingBlocks.Infrastructure.Export;
using Edvaniq.Testing;

using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.BuildingBlocks.Messaging.IntegrationTests;

// #573: hidden rows, derived types and children without an OwnerId are in the export too.
public sealed class UserDataExportTests(MySqlTestServer mysql) : IAsyncLifetime
{
    private readonly Uploads uploads = new();

    private TestService<NotesDbContext>? service;

    public async ValueTask InitializeAsync() =>
        service = TestService<NotesDbContext>.Create(
            "notes",
            await mysql.CreateDatabaseAsync("notes"),
            configure: services => services
                .AddUserDataExport<NotesDbContext, NotesExport>("notes")
                .AddSingleton<IUserExportFiles>(uploads));

    public async ValueTask DisposeAsync() => await service!.DisposeAsync();

    [Fact]
    public void Export_HoldsEveryRowOfTheUser_AndNothingElse()
    {
        var alice = NewUser("alice");
        var bob = NewUser("bob");
        var lines = Seed(alice);
        Seed(bob);

        var export = UserExport.Of(service!.Host.Services, alice);

        Assert.Equal(new SortedDictionary<string, int> { ["Entry"] = 2, ["Note"] = 2, ["NoteLine"] = 2 }, export.Rows);
        Assert.Equal(lines.Order(), export.Tables.GetProperty("noteLine").EnumerateArray().Select(line => line.GetProperty("id").GetGuid()).Order());
        Assert.DoesNotContain(bob, export.Json + export.Html, StringComparison.Ordinal);
        Assert.Contains("Exported 6 rows and 0 files of a user", service.Logs, StringComparison.Ordinal);
        Assert.DoesNotContain(alice, service.Logs, StringComparison.Ordinal);
    }

    [Fact]
    public void Origin_NamesEveryFileWithItsHash_ButNotTheAccount()
    {
        var alice = NewUser("alice");
        Seed(alice);
        uploads.Files = [new ExportFile("a.txt", "a", () => new MemoryStream([1])), new ExportFile("gone.txt", "gone", () => null)];

        var export = UserExport.Of(service!.Host.Services, alice);

        Assert.Equal(["files/a.txt", "notes.html", "notes.json"], export.NamedHashes.Keys);
        Assert.Equal(export.Hashes, export.NamedHashes);
        Assert.Equal(export.Root.GetProperty("exportedAt").GetDateTime(), export.Origin.GetProperty("createdAt").GetDateTime());
        Assert.DoesNotContain(alice, export.Origin.GetRawText(), StringComparison.Ordinal);
    }

    // "Alice" and "alice" are two users.
    [Fact]
    public void Export_OfTheSameNameInOtherCase_IsEmpty()
    {
        var id = Guid.NewGuid().ToString("N");
        Seed($"alice-{id}");

        Assert.All(UserExport.Of(service!.Host.Services, $"Alice-{id}").Rows, table => Assert.Equal(0, table.Value));
    }

    // Nobody may take half an export for a whole one.
    [Fact]
    public void ExportThatFailsHalfway_IsNoValidZip()
    {
        var alice = NewUser("alice");
        Seed(alice);
        uploads.Files = [new ExportFile("a.txt", "a", () => new MemoryStream([1])), new ExportFile("b.txt", "b", () => throw new IOException("disk gone"))];
        using var output = new MemoryStream();
        using var scope = service!.Scope();

        Assert.Throws<IOException>(() => scope.ServiceProvider.GetRequiredService<IUserDataExport>().Write(alice, output));

        Assert.True(output.Length > 0);
        Assert.Throws<InvalidDataException>(() => new ZipArchive(new MemoryStream(output.ToArray()), ZipArchiveMode.Read).Entries.Count);
    }

    private static string NewUser(string name) => $"{name}-{Guid.NewGuid():N}";

    private List<Guid> Seed(string user)
    {
        var lines = new[] { new NoteLine { Id = Guid.NewGuid() }, new NoteLine { Id = Guid.NewGuid() } };
        service!.Save((db, _) =>
        {
            db.Notes.Add(new Note { Id = Guid.NewGuid(), OwnerId = user, Lines = [lines[0]] });
            db.Notes.Add(new Note { Id = Guid.NewGuid(), OwnerId = user, Hidden = true, Lines = [lines[1]] });
            db.Entries.Add(new Entry { Id = Guid.NewGuid(), OwnerId = user });
            db.Entries.Add(new ArchivedEntry { Id = Guid.NewGuid(), OwnerId = user });
        });
        return [.. lines.Select(line => line.Id)];
    }

    private sealed class NotesExport : ExportPlan
    {
        public NotesExport()
        {
            Table<Note>("Notizen");
            Table<Entry>("Einträge");
            Table<NoteLine>("Zeilen", user => line => line.Note.OwnerId == user);
        }
    }

    private sealed class Uploads : IUserExportFiles
    {
        public IReadOnlyList<ExportFile> Files { get; set; } = [];

        public IReadOnlyList<ExportFile> Of(string userId) => Files;
    }
}