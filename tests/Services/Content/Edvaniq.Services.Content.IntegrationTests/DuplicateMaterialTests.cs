using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;
using Edvaniq.Services.Content.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Content.IntegrationTests;

// #530: the same material twice in a goal gets 409, nothing is stored, charged or asked.
public sealed class DuplicateMaterialTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private const string Text = "Licht spaltet in den Blättern Wasser.\n\nDabei entsteht Sauerstoff für die Luft.";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // Other line ends, spaces and blank lines are the same text, the first document is named.
    [Fact]
    public async Task SameText_AgainInTheGoal_IsRefused_AndNothingIsStored()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var first = await CreatedAsync(await PasteAsync(client, Text));

        using var again = await PasteAsync(client, "  Licht spaltet  in den Blättern\tWasser.  \r\n\r\n\r\n\r\nDabei entsteht Sauerstoff für die Luft.\r\n");

        await AssertDuplicateAsync(again, first);
        Assert.Equal([first], Documents(alice));
        Assert.Equal(0, Query(db => db.AiAttempts.IgnoreQueryFilters().Count(attempt => attempt.DocumentId == first)));
    }

    [Fact]
    public async Task OneWordChanged_IsNewMaterial()
    {
        using var client = ClientFor(NewUser());
        await CreatedAsync(await PasteAsync(client, Text));

        using var changed = await PasteAsync(client, Text.Replace("Luft", "Erde", StringComparison.Ordinal));

        Assert.Equal(HttpStatusCode.Created, changed.StatusCode);
    }

    // Bob gets his own document with Alice's text, and his answer says nothing about hers.
    [Fact]
    public async Task SameMaterial_OfAnotherUser_IsNoDuplicate()
    {
        using var alice = ClientFor(NewUser());
        var bob = NewUser();
        using var bobsClient = ClientFor(bob);
        await CreatedAsync(await PasteAsync(alice, Text));
        await CreatedAsync(await UploadAsync(alice, "Gleiche Datei."));

        var pasted = await CreatedAsync(await PasteAsync(bobsClient, Text));
        var uploaded = await CreatedAsync(await UploadAsync(bobsClient, "Gleiche Datei."));

        Assert.Equal(new[] { pasted, uploaded }.Order(), Documents(bob).Order());
    }

    [Fact]
    public async Task SameText_InAnotherGoal_IsNoDuplicate()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        await CreatedAsync(await PasteAsync(client, Text));

        using var other = await client.PostAsJsonAsync(
            "/documents", new { text = Text, learningGoalId = service.Planning.AnotherGoalOf(alice), confirmation = "material-1" }, Cancel);

        Assert.Equal(HttpStatusCode.Created, other.StatusCode);
    }

    // The bytes of the second upload are deleted again, only the first file stays.
    [Fact]
    public async Task SameFile_AgainInTheGoal_IsRefused_AndItsBytesAreGone()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var first = await CreatedAsync(await UploadAsync(client, "Eine Datei über Licht und Wasser."));

        using var again = await UploadAsync(client, "Eine Datei über Licht und Wasser.");

        await AssertDuplicateAsync(again, first);
        Assert.Equal([first], Documents(alice));
        Assert.Equal(1, Query(db => db.StoredFiles.IgnoreQueryFilters().Count(file => file.OwnerId == alice)));
    }

    // A file and a pasted text are never the same material, even with the same content.
    [Fact]
    public async Task FileAndPastedText_OfTheSameContent_AreNoDuplicates()
    {
        using var client = ClientFor(NewUser());
        await CreatedAsync(await UploadAsync(client, Text));

        Assert.Equal(HttpStatusCode.Created, (await PasteAsync(client, Text)).StatusCode);
    }

    [Fact]
    public async Task DeletedDocument_FreesItsMaterial()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var pasted = await CreatedAsync(await PasteAsync(client, Text));
        var uploaded = await CreatedAsync(await UploadAsync(client, "Noch eine Datei."));

        await DeleteAsync(client, pasted);
        await DeleteAsync(client, uploaded);

        await CreatedAsync(await PasteAsync(client, Text));
        await CreatedAsync(await UploadAsync(client, "Noch eine Datei."));
        Assert.Equal(2, Documents(alice).Count);
    }

    // Two at once: the index lets one through, the other gets the same 409 as one after it.
    [Fact]
    public async Task SameTextTwiceAtOnce_GivesOneDocument()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);

        var responses = await Task.WhenAll(PasteAsync(client, Text), PasteAsync(client, Text));

        var created = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
        var refused = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
        var id = await CreatedAsync(created);
        await AssertDuplicateAsync(refused, id);
        Assert.Equal([id], Documents(alice));
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    private static async Task AssertDuplicateAsync(HttpResponseMessage response, Guid existing)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Cancel);
        Assert.Equal(DuplicateMaterialException.Title, problem.GetProperty("title").GetString());
        Assert.Equal(DuplicateMaterialException.Code, problem.GetProperty("code").GetString());
        Assert.Equal(existing, problem.GetProperty("documentId").GetGuid());
    }

    private static async Task<Guid> CreatedAsync(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("id").GetGuid();
        }
    }

    private static Task<HttpResponseMessage> PasteAsync(HttpClient client, string text) =>
        client.PostAsJsonAsync("/documents", new { text, confirmation = "material-1" }, Cancel);

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient client, string content)
    {
        using var file = new ByteArrayContent(Encoding.UTF8.GetBytes($"{content} Ein Text mit genug Worten zum Lernen."));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        using var form = new MultipartFormDataContent { { file, "file", "Notizen.txt" } };
        return await client.PostAsync("/documents/files?confirmation=material-1", form, Cancel);
    }

    private static async Task DeleteAsync(HttpClient client, Guid id)
    {
        using var response = await client.DeleteAsync($"/documents/{id}", Cancel);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private List<Guid> Documents(string user) =>
        Query(db => db.Documents.IgnoreQueryFilters().Where(document => document.OwnerId == user).Select(document => document.Id).ToList());

    private T Query<T>(Func<ContentDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<ContentDbContext>());
    }

    private HttpClient ClientFor(string user)
    {
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        return client;
    }

    private static string NewUser() => $"alice-{Guid.NewGuid():N}";
}