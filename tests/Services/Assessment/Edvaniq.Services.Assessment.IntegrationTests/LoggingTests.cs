using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Contracts;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Assessment.Domain;
using Edvaniq.Services.Assessment.Infrastructure;
using Edvaniq.Services.Content.Contracts;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Assessment.IntegrationTests;

// #503: what a question says never gets into the log, not even with an error.
public sealed class LoggingTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly string _alice = $"alice-{Guid.NewGuid():N}";
    private readonly string _marker = $"Marke{Guid.NewGuid():N}";
    private readonly Guid _topic = Guid.NewGuid();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Questions_FromTheEventToTheFlag_LogNoText()
    {
        await service.AddKnownTopicAsync(_alice, _topic);
        var broken = Item($"Kaputt {_marker}", answer: 7);
        await HandledAsync(await PublishAsync(Item($"Frage {_marker}"), broken));
        using var client = ClientFor(_alice);

        using var asked = await client.PostAsJsonAsync("/attempts", new { topicId = _topic }, Cancel);
        Assert.Equal(HttpStatusCode.Created, asked.StatusCode);
        var attempt = await asked.Content.ReadFromJsonAsync<JsonElement>(Cancel);
        using var answered = await client.PostAsJsonAsync(
            $"/attempts/{attempt.GetProperty("id").GetGuid()}/answer", new { option = 0, responseTimeMs = 3000 }, Cancel);
        Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
        using var flagged = await client.PostAsync($"/questions/{attempt.GetProperty("questionId").GetGuid()}/flag", null, Cancel);
        Assert.Equal(HttpStatusCode.NoContent, flagged.StatusCode);

        Assert.NotEmpty(service.Logs.Containing($"{broken.ItemId}"));
        service.Logs.AssertNone(_marker);
    }

    [Theory]
    [InlineData("""{"topicId":"MARKER"}""")]
    [InlineData("""{"topicId":"MARKER"MARKER""")]
    [InlineData("""{"topicId":["MARKER"]}""")]
    public async Task InvalidRequest_LogsNothingOfIt(string body)
    {
        using var client = ClientFor(_alice);
        using var content = new StringContent(body.Replace("MARKER", _marker, StringComparison.Ordinal), Encoding.UTF8, "application/json");

        using var response = await client.PostAsync("/attempts", content, Cancel);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        service.Logs.AssertNone(_marker);
    }

    [Fact]
    public async Task TextTheDatabaseRefuses_IsNotLogged()
    {
        await service.AddKnownTopicAsync(_alice, _topic);
        Guid message;
        Execute("ALTER TABLE Questions MODIFY Text varchar(100) NOT NULL");
        try
        {
            message = await PublishAsync(Item($"{_marker} {new string('x', 100)}"));
            await WaitForAsync(() => Logged("Data too long"), "The consumer did not run into the refused text.");
        }
        finally
        {
            Execute("ALTER TABLE Questions MODIFY Text varchar(2000) NOT NULL");
        }

        await HandledAsync(message);
        service.Logs.AssertNone(_marker);
    }

    [Fact]
    public async Task DuplicateQuestion_LogsNoText()
    {
        var id = Guid.NewGuid();
        await AddQuestionAsync(id);

        await Assert.ThrowsAsync<DbUpdateException>(() => AddQuestionAsync(id));

        Assert.True(Logged("Duplicate entry"));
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

        Assert.Contains(nameof(BlockQuiz.BlockId), unique);
        Assert.Empty(unique.Intersect([nameof(Question.Text), nameof(Question.Options), nameof(Question.Explanation)]));
    }

    private async Task AddQuestionAsync(Guid id)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AssessmentDbContext>();
        db.Questions.Add(Question.Create(
            id, _alice, _topic, Guid.NewGuid(), 0, Guid.NewGuid(), $"Frage {_marker}", [$"A {_marker}", $"B {_marker}"], 1, $"Weil {_marker}", 1,
            "simulated", "questions-1", Seed.Now));
        await db.SaveChangesAsync(Cancel);
    }

    private bool Logged(string error) =>
        service.Logs.Entries.Any(entry => entry.Level == LogLevel.Error && entry.Text.Contains(error, StringComparison.Ordinal));

    private GeneratedItem Item(string text, int answer = 1) =>
        new(Guid.NewGuid(), ItemKind.Question, Guid.NewGuid(), Guid.NewGuid(), "simulated", "questions-1",
            new GeneratedQuestion(text, [$"A {_marker}", $"B {_marker}", $"C {_marker}", $"D {_marker}"], answer, $"Weil {_marker}", 1));

    private async Task<Guid> PublishAsync(params GeneratedItem[] items)
    {
        var id = Guid.NewGuid();
        var generated = new ItemsGenerated(_alice, Guid.NewGuid(), 0, items, _topic);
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

    private T Query<T>(Func<AssessmentDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<AssessmentDbContext>());
    }
}