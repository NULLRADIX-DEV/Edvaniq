using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Content.Contracts;
using Edvaniq.Services.Knowledge.Contracts;
using Edvaniq.Services.Knowledge.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Knowledge.IntegrationTests;

// #1219: the preview names the topics a deletion of the document would take, and changes nothing
public sealed class RemovedTopicTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly string Changed = EventRoute.For(typeof(TopicsChanged)).Subject;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Preview_NamesWhatTheDeletionTakes()
    {
        var alice = $"alice-{Guid.NewGuid():N}";
        var goal = Guid.NewGuid();
        using var client = ClientFor(alice);
        var document = Analysis(
            alice,
            goal,
            ("Photosynthese", null), ("Lichtreaktion", 0), ("Dunkelreaktion", 0),
            ("Genetik", null), ("Mutation", 3),
            ("Zellatmung", null), ("Glykolyse", 5),
            ("Evolution", null),
            ("Botanik", null), ("Blatt", 8));
        await DeliverAsync(document);
        await DeliverAsync(Analysis(alice, goal, ("Zellatmung", null), ("Evolution", null)));
        var ids = Ids(alice);

        // A hidden subtopic of a shown topic, a hidden topic with a shown subtopic, and a hidden topic that stays
        await HideAsync(client, ids["Dunkelreaktion"]);
        await HideAsync(client, ids["Genetik"]);
        await HideAsync(client, ids["Zellatmung"]);

        // Botanik stays for the user's own subtopic
        using var added = await client.PostAsJsonAsync("/topics", new { name = "Wurzel", parentId = ids["Botanik"] }, Cancel);
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);

        var preview = await PreviewAsync(client, document.DocumentId);
        await DeliverAsync(new DocumentDeleted(alice, document.DocumentId, goal));

        Assert.Equal(
            [
                ("Photosynthese", null, false),
                ("Lichtreaktion", ids["Photosynthese"], false),
                ("Dunkelreaktion", ids["Photosynthese"], true),
                ("Genetik", null, true),
                ("Mutation", ids["Genetik"], true),
                ("Glykolyse", ids["Zellatmung"], true),
                ("Blatt", ids["Botanik"], false),
            ],
            preview.Select(topic => (topic.Name, topic.ParentId, topic.Hidden)));
        Assert.Equal(preview.Select(topic => topic.Id).Order(), Events(alice)[^1].DeletedTopics!.Select(topic => topic.TopicId).Order());
        Assert.Equal(["Botanik", "Evolution", "Wurzel", "Zellatmung"], Ids(alice).Keys.Order(StringComparer.Ordinal));
        Assert.Empty(await PreviewAsync(client, document.DocumentId));
    }

    [Fact]
    public async Task Preview_ChangesNothing()
    {
        var alice = $"alice-{Guid.NewGuid():N}";
        using var client = ClientFor(alice);
        var document = Analysis(alice, Guid.NewGuid(), ("Photosynthese", null), ("Lichtreaktion", 0));
        await DeliverAsync(document);
        var before = State(alice, document.DocumentId);

        Assert.Equal(2, (await PreviewAsync(client, document.DocumentId)).Count);
        Assert.Equal(2, (await PreviewAsync(client, document.DocumentId)).Count);

        Assert.Equal((2, 2, false, 1), before);
        Assert.Equal(before, State(alice, document.DocumentId));
    }

    // #562: a confirmed main topic has no section of its own, only its subtopics do
    [Fact]
    public async Task MainTopicWithoutSections_GoesWithItsSubtopics_OneWithOtherMaterialStays()
    {
        var alice = $"alice-{Guid.NewGuid():N}";
        var goal = Guid.NewGuid();
        using var client = ClientFor(alice);
        await DeliverAsync(Analysis(alice, goal, ("Genetik", null)));
        var known = Ids(alice)["Genetik"];
        await HideAsync(client, known);
        DocumentAnalyzed Lesson(string name) => new(
            alice, Guid.NewGuid(), [new(name, null, []), new($"{name} eins", 0, [Guid.NewGuid()]), new($"{name} zwei", 0, [Guid.NewGuid()])], goal);
        var cell = Lesson("Zelle");
        var genetics = Lesson("Genetik");
        await DeliverAsync(cell);
        await DeliverAsync(genetics);

        var ofCell = await PreviewAsync(client, cell.DocumentId);
        var ofGenetics = await PreviewAsync(client, genetics.DocumentId);
        await DeliverAsync(new DocumentDeleted(alice, cell.DocumentId, goal));
        await DeliverAsync(new DocumentDeleted(alice, genetics.DocumentId, goal));

        Assert.Equal(["Zelle", "Zelle eins", "Zelle zwei"], ofCell.Select(topic => topic.Name));
        Assert.Equal([("Genetik eins", known, true), ("Genetik zwei", known, true)], ofGenetics.Select(topic => (topic.Name, topic.ParentId!.Value, topic.Hidden)));
        Assert.Equal([("Genetik", known)], Ids(alice).Select(topic => (topic.Key, topic.Value)));
    }

    // Names Knowledge can't tell apart share a topic, the texts of both stay
    [Fact]
    public async Task TextsOfCSharpAndCPlusPlus_ShareATopic_UntilTheLastIsDeleted()
    {
        var alice = $"alice-{Guid.NewGuid():N}";
        var goal = Guid.NewGuid();
        using var client = ClientFor(alice);
        var sharp = Analysis(alice, goal, ("C#", null));
        var plus = Analysis(alice, goal, ("C++", null));
        await DeliverAsync(sharp);
        await DeliverAsync(plus);

        Assert.Equal("C#", Assert.Single(Ids(alice)).Key);
        Assert.Equal((1, 1), (Sections(sharp.DocumentId), Sections(plus.DocumentId)));
        Assert.Empty(await PreviewAsync(client, sharp.DocumentId));

        await DeliverAsync(new DocumentDeleted(alice, sharp.DocumentId, goal));

        Assert.Equal("C#", Assert.Single(Ids(alice)).Key);
        Assert.Equal("C#", Assert.Single(await PreviewAsync(client, plus.DocumentId)).Name);
    }

    [Fact]
    public async Task ForeignUnknownAndEmptyDocuments_LookTheSame()
    {
        var alice = $"alice-{Guid.NewGuid():N}";
        var bob = $"bob-{Guid.NewGuid():N}";
        var ofAlice = Analysis(alice, Guid.NewGuid(), ("Photosynthese", null));
        var empty = Analysis(bob, Guid.NewGuid());
        await DeliverAsync(ofAlice);
        await DeliverAsync(empty);
        using var client = ClientFor(bob);

        foreach (var document in new[] { ofAlice.DocumentId, empty.DocumentId, Guid.NewGuid() })
        {
            using var response = await client.GetAsync($"/documents/{document}/removed-topics", Cancel);

            Assert.Equal((HttpStatusCode.OK, "[]"), (response.StatusCode, await response.Content.ReadAsStringAsync(Cancel)));
        }
    }

    private static async Task HideAsync(HttpClient client, Guid topic)
    {
        using var response = await client.PutAsync($"/topics/{topic}/hidden", null, Cancel);
        Assert.True(response.IsSuccessStatusCode);
    }

    private static async Task<List<Removed>> PreviewAsync(HttpClient client, Guid document) =>
        (await client.GetFromJsonAsync<List<Removed>>($"/documents/{document}/removed-topics", Cancel))!;

    // One section per topic, a parent is the index of an earlier topic.
    private static DocumentAnalyzed Analysis(string user, Guid goal, params (string Name, int? Parent)[] topics) =>
        new(user, Guid.NewGuid(), [.. topics.Select(topic => new TopicSuggestion(topic.Name, topic.Parent, [Guid.NewGuid()]))], goal);

    private int Sections(Guid document) => Query(db => db.TopicSections.IgnoreQueryFilters().Count(section => section.DocumentId == document));

    private async Task DeliverAsync<T>(T integrationEvent)
    {
        var id = Guid.NewGuid();
        await service.Services.GetRequiredService<InMemoryTransport>().PublishAsync(
            new OutgoingMessage(EventRoute.For(typeof(T)).Subject, id, JsonSerializer.Serialize(integrationEvent, JsonSerializerOptions.Web), null), Cancel);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (Query(db => db.Set<InboxMessage>().Count(entry => entry.MessageId == id)) == 0)
        {
            Assert.True(DateTime.UtcNow < deadline, $"The {typeof(T).Name} was not handled.");
            await Task.Delay(100, Cancel);
        }
    }

    private Dictionary<string, Guid> Ids(string user) =>
        Query(db => db.Topics.IgnoreQueryFilters().Where(topic => topic.OwnerId == user).ToDictionary(topic => topic.Name, topic => topic.Id));

    private (int Topics, int Sections, bool Deleted, int Events) State(string user, Guid document) =>
        (Ids(user).Count,
         Query(db => db.TopicSections.IgnoreQueryFilters().Count(section => section.OwnerId == user)),
         Query(db => db.DeletedDocuments.IgnoreQueryFilters().Any(deleted => deleted.DocumentId == document)),
         Events(user).Count);

    private List<TopicsChanged> Events(string user) =>
        [.. Query(db => db.Set<OutboxMessage>().Where(message => message.Subject == Changed).OrderBy(message => message.Id).ToList())
            .Select(message => JsonSerializer.Deserialize<TopicsChanged>(message.Payload, JsonSerializerOptions.Web)!)
            .Where(changed => changed.UserId == user)];

    private T Query<T>(Func<KnowledgeDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>());
    }

    private HttpClient ClientFor(string user)
    {
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        return client;
    }

    private sealed record Removed(Guid Id, Guid? ParentId, string Name, bool Hidden);
}