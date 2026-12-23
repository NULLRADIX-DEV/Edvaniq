using System.Text.Json;
using System.Text.RegularExpressions;

using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Contracts;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Content.Api;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Contracts;
using Edvaniq.Services.Content.Domain;
using Edvaniq.Services.Content.Infrastructure;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Content.IntegrationTests;

// #498: cards made before Flashcards was there go out once, however often the command runs.
public sealed class CardCommandTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly DateTime Now = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Resend_SendsUnsentCardsOfEveryUser_OnePerTopic_AndOnlyOnce()
    {
        var (alice, bob) = (NewUser("alice"), NewUser("bob"));
        var ofAlice = await AddCardsAsync(alice, topics: 2);
        var ofBob = await AddCardsAsync(bob, topics: 1);

        var (exitCode, output, error) = await RunAsync(null, "cards", "resend");
        var again = await RunAsync(null, "cards", "resend");

        Assert.Equal((CardCommand.Ok, ""), (exitCode, error));
        Assert.Matches(new Regex("^cards sent: [0-9]+, left out: [0-9]+$"), output.Trim());
        Assert.StartsWith("cards sent: 0,", again.Output, StringComparison.Ordinal);
        var sent = SentTo(alice);
        Assert.Equal(2, sent.Count);
        Assert.Equal(
            ofAlice.Select(card => (card.Id, card.DocumentId, (Guid?)card.TopicId, card.SectionId, card.ModelId, card.PromptVersion, card.Front, card.Back)).Order(),
            sent.SelectMany(generated => generated.Items.Select(item =>
                (item.ItemId, generated.DocumentId, generated.TopicId, item.SectionId, item.ModelId, item.PromptVersion, item.Card!.Front, item.Card.Back))).Order());
        Assert.All(sent.SelectMany(generated => generated.Items), item => Assert.Equal((ItemKind.Card, null), (item.Kind, item.Question)));
        Assert.Equal(ofBob.Select(card => card.Id).Order(), Assert.Single(SentTo(bob)).Items.Select(item => item.ItemId).Order());
        Assert.All(ofAlice.Concat(ofBob), card => Assert.NotNull(Stored(card.Id)!.SentAt));
    }

    // The worker sent them when it made them, once more would bring back what the user deleted.
    [Fact]
    public async Task CardsTheWorkerSent_AreNotSentAgain()
    {
        var alice = NewUser("alice");
        var cards = await AddCardsAsync(alice, topics: 1, sent: true);

        await RunAsync(null, "cards", "resend");

        Assert.Empty(SentTo(alice));
        Assert.All(cards, card => Assert.Equal(Now, Stored(card.Id)!.SentAt));
    }

    [Fact]
    public async Task CardsOfADeletedUser_AreLeftOut()
    {
        var alice = NewUser("alice");
        var cards = await AddCardsAsync(alice, topics: 1);
        await ChangeAsync(db => db.Set<DeletedUser>().Add(DeletedUser.Of(alice, Now)));

        var (exitCode, output, _) = await RunAsync(null, "cards", "resend");

        Assert.Equal(CardCommand.Ok, exitCode);
        Assert.Contains($"left out: {cards.Count}", output, StringComparison.Ordinal);
        Assert.Empty(SentTo(alice));
        await ChangeAsync(db => db.Cards.RemoveRange(db.Cards.IgnoreQueryFilters().Where(card => card.OwnerId == alice)));
    }

    [Fact]
    public async Task DocumentDeletedMeanwhile_SendsNothing()
    {
        var alice = NewUser("alice");
        var cards = await AddCardsAsync(alice, topics: 1);

        var (exitCode, output, _) = await RunAsync(
            () => ChangeAsync(db => db.Documents.RemoveRange(db.Documents.IgnoreQueryFilters().Where(document => document.OwnerId == alice))),
            "cards", "resend");

        Assert.Equal(CardCommand.Ok, exitCode);
        Assert.Equal($"cards sent: 0, left out: {cards.Count}", output.Trim());
        Assert.Empty(SentTo(alice));
    }

    [Theory]
    [InlineData("cards")]
    [InlineData("cards", "send")]
    [InlineData("cards", "resend", "all")]
    public async Task OtherArguments_PrintTheUsage(params string[] args)
    {
        var (exitCode, output, error) = await RunAsync(null, args);

        Assert.Equal((CardCommand.Invalid, "", "Usage: cards resend"), (exitCode, output, error.Trim()));
    }

    // The running API can't read across users.
    [Fact]
    public void Api_HasNoCardResend()
    {
        using var scope = service.Services.CreateScope();

        Assert.Null(scope.ServiceProvider.GetService<ICardResend>());
    }

    private static string NewUser(string name) => $"{name}-{Guid.NewGuid():N}";

    // One document, two cards per topic.
    private async Task<List<Card>> AddCardsAsync(string user, int topics, bool sent = false)
    {
        var cards = new List<Card>();
        await ChangeAsync(db =>
        {
            var document = Document.Paste(user, Guid.NewGuid(), null, "Licht spaltet Wasser in der Lichtreaktion der Photosynthese.", Now);
            db.Documents.Add(document);
            var sections = document.Split();
            db.Sections.AddRange(sections);
            for (var i = 0; i < topics * 2; i += 2)
            {
                var pool = QuestionPool.For(document, Guid.NewGuid(), Now, [QuestionGeneration.KeyOf("Was spaltet Licht?")]);
                db.QuestionPools.Add(pool);
                cards.Add(Card.Of(pool, Guid.NewGuid(), sections[0].Id, "Simulated", "questions-9", $"Frage {i}", $"Antwort {i}", Now));
                cards.Add(Card.Of(pool, Guid.NewGuid(), sections[0].Id, "Simulated", "questions-9", $"Frage {i + 1}", $"Antwort {i + 1}", Now));
            }

            db.Cards.AddRange(cards);
            if (!sent)
            {
                cards.ForEach(card => db.Entry(card).Property(entry => entry.SentAt).CurrentValue = null);
            }
        });
        return cards;
    }

    private async Task<(int ExitCode, string Output, string Error)> RunAsync(Func<Task>? meanwhile, params string[] args)
    {
        await using var host = service.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            CardCommand.Register(services);
            if (meanwhile is not null)
            {
                var real = services.Single(entry => entry.ServiceType == typeof(IEventOutbox)).ImplementationFactory!;
                services.AddScoped<IEventOutbox>(provider => new SlowOutbox((IEventOutbox)real(provider), meanwhile));
            }
        }));
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = await CardCommand.RunAsync(host.Services, args, output, error);
        return (exitCode, output.ToString(), error.ToString());
    }

    private List<ItemsGenerated> SentTo(string user)
    {
        var subject = EventRoute.For(typeof(ItemsGenerated)).Subject;
        return [.. Query(db => db.Set<OutboxMessage>().AsNoTracking().Where(message => message.Subject == subject).Select(message => message.Payload).ToList())
            .Select(payload => JsonSerializer.Deserialize<ItemsGenerated>(payload, EventJson.Options)!)
            .Where(generated => generated.UserId == user)];
    }

    private Card? Stored(Guid id) => Query(db => db.Cards.IgnoreQueryFilters().AsNoTracking().SingleOrDefault(card => card.Id == id));

    private async Task ChangeAsync(Action<ContentDbContext> change)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ContentDbContext>();
        change(db);
        await db.SaveChangesAsync(Cancel);
    }

    private T Query<T>(Func<ContentDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<ContentDbContext>());
    }

    // Lets something else finish between the look and the save, once.
    private sealed class SlowOutbox(IEventOutbox inner, Func<Task> meanwhile) : IEventOutbox
    {
        private bool _waited;

        public void Add(IIntegrationEvent integrationEvent)
        {
            if (!_waited)
            {
                _waited = true;
                Task.Run(meanwhile).GetAwaiter().GetResult();
            }

            inner.Add(integrationEvent);
        }
    }
}