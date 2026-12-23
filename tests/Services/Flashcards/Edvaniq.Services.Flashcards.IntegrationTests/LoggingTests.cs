using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Contracts;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Content.Contracts;
using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Services.Flashcards.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// #503: what is on a card never gets into the log, not even with an error.
public sealed class LoggingTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly string _alice = $"alice-{Guid.NewGuid():N}";
    private readonly string _marker = $"Marke{Guid.NewGuid():N}";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Cards_FromCreatingToFlagging_LogNoText()
    {
        using var client = ClientFor(_alice);
        var topicId = service.Knowledge.AddTopic(_alice);
        using var created = await client.PostAsJsonAsync("/cards", new { topicId, front = $"Frage {_marker}", back = $"Antwort {_marker}" }, Cancel);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("cards")[0].GetProperty("id").GetGuid();
        using var edited = await client.PutAsJsonAsync(
            $"/cards/{id}", new { front = $"Neu {_marker}", back = $"Neu {_marker}", explanation = $"Weil {_marker}" }, Cancel);
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        using var reviewed = await client.PostAsJsonAsync($"/cards/{id}/reviews", new { number = 1, rating = "good", responseTimeMs = 3000 }, Cancel);
        Assert.Equal(HttpStatusCode.OK, reviewed.StatusCode);
        using var flagged = await client.PostAsync($"/cards/{id}/flag", null, Cancel);
        Assert.Equal(HttpStatusCode.NoContent, flagged.StatusCode);
        var answer = service.Assessment.AddAnswer(_alice, $"Frage {_marker}", [$"Antwort {_marker}"]);
        using var saved = await client.PostAsJsonAsync("/cards/from-answer", new { answerId = answer.Id }, Cancel);
        Assert.Equal(HttpStatusCode.Created, saved.StatusCode);

        Assert.NotEmpty(service.Logs.Entries);
        service.Logs.AssertNone(_marker);
    }

    [Fact]
    public async Task GeneratedCards_ValidOrNot_LogNoText()
    {
        var broken = Item($"Frage {_marker}", "");

        await HandledAsync(await PublishAsync(Item($"Frage {_marker}", $"Antwort {_marker}"), broken));

        Assert.NotEmpty(service.Logs.Containing($"{broken.ItemId}"));
        service.Logs.AssertNone(_marker);
    }

    [Theory]
    [InlineData("""{"topicId":"MARKER","front":"MARKER","back":"MARKER"}""")]
    [InlineData("""{"front":"MARKER"MARKER""")]
    [InlineData("""{"front":["MARKER"],"back":"MARKER"}""")]
    [InlineData("""{"front":"MARKER","back":""}""")]
    public async Task InvalidRequest_LogsNoText(string body)
    {
        using var client = ClientFor(_alice);
        using var content = new StringContent(body.Replace("MARKER", _marker, StringComparison.Ordinal), Encoding.UTF8, "application/json");

        using var response = await client.PostAsync("/cards", content, Cancel);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        service.Logs.AssertNone(_marker);
    }

    [Fact]
    public async Task TextTheDatabaseRefuses_IsNotLogged()
    {
        var front = $"{_marker} {new string('x', 100)}";
        using var client = ClientFor(_alice);
        Guid message;
        Execute("ALTER TABLE Cards MODIFY Front varchar(100) NOT NULL");
        try
        {
            using var response = await client.PostAsJsonAsync(
                "/cards", new { topicId = service.Knowledge.AddTopic(_alice), front, back = _marker }, Cancel);
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            Assert.DoesNotContain(_marker, await response.Content.ReadAsStringAsync(Cancel), StringComparison.OrdinalIgnoreCase);
            var refused = Refused();
            Assert.True(refused > 0, "The refused text left no line.");

            message = await PublishAsync(Item(front, _marker));
            await WaitForAsync(() => Refused() > refused, "The consumer did not run into the refused text.");
        }
        finally
        {
            Execute("ALTER TABLE Cards MODIFY Front varchar(500) NOT NULL");
        }

        await HandledAsync(message);
        service.Logs.AssertNone(_marker);
    }

    [Fact]
    public async Task DuplicateCard_LogsNoText()
    {
        var question = Guid.NewGuid();
        await AddMistakeAsync(question);

        await Assert.ThrowsAsync<DbUpdateException>(() => AddMistakeAsync(question));

        Assert.Contains(service.Logs.Entries, entry => entry.Level == LogLevel.Error && entry.Text.Contains("Duplicate entry", StringComparison.Ordinal));
        service.Logs.AssertNone(_marker);
    }

    // MySQL names the value of a duplicate key in its error, and that error is logged.
    [Fact]
    public void NoUniqueKey_CoversText()
    {
        var unique = Query(db => db.Model.GetEntityTypes()
            .SelectMany(type => type.GetIndexes().Where(index => index.IsUnique).SelectMany(index => index.Properties)
                .Concat(type.GetKeys().SelectMany(key => key.Properties)))
            .Select(property => property.Name)
            .ToHashSet());

        Assert.Contains(nameof(Card.QuestionId), unique);
        Assert.Empty(unique.Intersect([nameof(Card.Front), nameof(Card.Back), nameof(Card.Explanation)]));
    }

    private async Task AddMistakeAsync(Guid question)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>();
        var source = new CardSource(Guid.NewGuid(), Guid.NewGuid(), "simulated", "questions-9");
        db.Cards.Add(Card.CreateMistake(_alice, Guid.NewGuid(), question, $"Frage {_marker}", _marker, _marker, source, Seed.Now));
        await db.SaveChangesAsync(Cancel);
    }

    private int Refused() =>
        service.Logs.Entries.Count(entry => entry.Level == LogLevel.Error && entry.Text.Contains("Data too long", StringComparison.Ordinal));

    private static GeneratedItem Item(string front, string back) =>
        new(Guid.NewGuid(), ItemKind.Card, Guid.NewGuid(), Guid.NewGuid(), "simulated", "questions-9", null, new GeneratedCard(front, back));

    private async Task<Guid> PublishAsync(params GeneratedItem[] items)
    {
        var id = Guid.NewGuid();
        var generated = new ItemsGenerated(_alice, Guid.NewGuid(), 0, items, Guid.NewGuid());
        await service.Services.GetRequiredService<InMemoryTransport>().PublishAsync(
            new OutgoingMessage(EventRoute.For(typeof(ItemsGenerated)).Subject, id, JsonSerializer.Serialize(generated, EventJson.Options), null), Cancel);
        return id;
    }

    private Task HandledAsync(Guid messageId) =>
        WaitForAsync(() => Query(db => db.Set<InboxMessage>().Any(entry => entry.MessageId == messageId)), "The event was not handled.");

    private static async Task WaitForAsync(Func<bool> condition, string because)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, because);
            await Task.Delay(100, Cancel);
        }
    }

    private HttpClient ClientFor(string user)
    {
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        return client;
    }

    private void Execute(string sql) => Query(db => db.Database.ExecuteSqlRaw(sql));

    private T Query<T>(Func<FlashcardsDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>());
    }
}