using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Contracts;
using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Services.Flashcards.Infrastructure;
using Edvaniq.Testing;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// #473: a flag and a review of the same card at the same moment.
public sealed class FlagRaceTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private readonly string _alice = $"alice-{Guid.NewGuid():N}";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Flag_ThatLosesToAReview_StillCounts_AndSendsOneEventEach()
    {
        var pair = await AddPairAsync();
        await using var host = HostWith<IFlaggedCards>(inner => new SlowFlags(inner, () => ReviewAsync(service, pair[0].Id, HttpStatusCode.OK)));

        await FlagAsync(host, pair[0].Id);

        Assert.All(pair, card => Assert.NotNull(Stored(card.Id).FlaggedAt));
        Assert.All(pair, card => Assert.Single(Flagged(card.Id)));
        Assert.Equal(1, Stored(pair[0].Id).ReviewCount);
        Assert.Single(Reviewed(pair[0].Id));
    }

    [Fact]
    public async Task Review_ThatLosesToAFlag_DoesNotCount()
    {
        var pair = await AddPairAsync();
        await using var host = HostWith<IAnswers>(inner => new SlowAnswers(inner, () => FlagAsync(service, pair[1].Id)));

        await ReviewAsync(host, pair[0].Id, HttpStatusCode.NotFound);

        var card = Stored(pair[0].Id);
        Assert.NotNull(card.FlaggedAt);
        Assert.Equal((0, null), (card.ReviewCount, card.DueOn));
        Assert.Equal(0, AnswerCount(card.Id));
        Assert.Empty(Reviewed(card.Id));
        Assert.All(pair, each => Assert.Single(Flagged(each.Id)));
    }

    // No order set here, the database decides, deadlocks included.
    [Fact]
    public async Task ManyAtOnce_FlagOnce_AndCountAtMostOneReview()
    {
        for (var round = 0; round < 5; round++)
        {
            var pair = await AddPairAsync();

            await Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
                i % 2 == 0 ? FlagAsync(service, pair[i / 2 % 2].Id) : ReviewAsync(service, pair[0].Id, HttpStatusCode.OK, HttpStatusCode.NotFound)));

            Assert.All(pair, card => Assert.Single(Flagged(card.Id)));
            var reviews = Stored(pair[0].Id).ReviewCount;
            Assert.InRange(reviews, 0, 1);
            Assert.Equal((reviews, reviews), (AnswerCount(pair[0].Id), Reviewed(pair[0].Id).Count));
        }
    }

    private async Task<IReadOnlyList<Card>> AddPairAsync()
    {
        var pair = await service.AddPairAsync(_alice);
        await service.AddKnownTopicAsync(_alice, pair[0].TopicId);
        return pair;
    }

    // The same service and database with one part wrapped.
    private WebApplicationFactory<Program> HostWith<T>(Func<T, T> wrap) where T : class =>
        service.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            var real = services.Single(entry => entry.ServiceType == typeof(T)).ImplementationType!;
            services.AddScoped(provider => wrap((T)ActivatorUtilities.CreateInstance(provider, real)));
        }));

    private async Task FlagAsync(WebApplicationFactory<Program> host, Guid cardId)
    {
        using var client = ClientOf(host);
        using var response = await client.PostAsync($"/cards/{cardId}/flag", null, Cancel);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private async Task ReviewAsync(WebApplicationFactory<Program> host, Guid cardId, params HttpStatusCode[] expected)
    {
        using var client = ClientOf(host);
        using var response = await client.PostAsJsonAsync($"/cards/{cardId}/reviews", new { number = 1, rating = "good", responseTimeMs = 0 }, Cancel);
        Assert.Contains(response.StatusCode, expected);
    }

    private HttpClient ClientOf(WebApplicationFactory<Program> host)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(_alice));
        return client;
    }

    private Card Stored(Guid cardId) => Query(db => db.Cards.IgnoreQueryFilters().AsNoTracking().Single(card => card.Id == cardId));

    private int AnswerCount(Guid cardId) => Query(db => db.Answers.IgnoreQueryFilters().Count(answer => answer.CardId == cardId));

    private List<ItemFlagged> Flagged(Guid cardId) => [.. Sent<ItemFlagged>().Where(sent => sent.ItemId == cardId)];

    private List<CardReviewed> Reviewed(Guid cardId) => [.. Sent<CardReviewed>().Where(sent => sent.ItemId == cardId)];

    private IEnumerable<T> Sent<T>()
    {
        var subject = EventRoute.For(typeof(T)).Subject;
        return Query(db => db.Set<OutboxMessage>().AsNoTracking().Where(message => message.Subject == subject).Select(message => message.Payload).ToList())
            .Select(payload => JsonSerializer.Deserialize<T>(payload, JsonSerializerOptions.Web)!);
    }

    private T Query<T>(Func<FlashcardsDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>());
    }

    // Lets the other request finish right before its first save.
    private sealed class SlowFlags(IFlaggedCards inner, Func<Task> other) : IFlaggedCards
    {
        private bool _waited;

        public Task<IReadOnlyList<Card>> FindBothDirectionsAsync(Guid id, CancellationToken cancellationToken) =>
            inner.FindBothDirectionsAsync(id, cancellationToken);

        public Task<IReadOnlyDictionary<Guid, DateTime>> LastReleasesAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
            inner.LastReleasesAsync(ids, cancellationToken);

        public async Task<bool> SaveAsync(CancellationToken cancellationToken)
        {
            if (!_waited)
            {
                _waited = true;
                await other();
                Assert.False(await inner.SaveAsync(cancellationToken));
                return false;
            }

            return await inner.SaveAsync(cancellationToken);
        }
    }

    private sealed class SlowAnswers(IAnswers inner, Func<Task> other) : IAnswers
    {
        private bool _waited;

        public Task<Card?> FindCardAsync(Guid cardId, CancellationToken cancellationToken) => inner.FindCardAsync(cardId, cancellationToken);

        public Task<bool> IsLearnableAsync(Guid cardId, CancellationToken cancellationToken) => inner.IsLearnableAsync(cardId, cancellationToken);

        public Task<Guid?> FindGoalAsync(Guid cardId, int number, CancellationToken cancellationToken) => inner.FindGoalAsync(cardId, number, cancellationToken);

        public Task<Answer?> FindAsync(Guid cardId, int number, CancellationToken cancellationToken) => inner.FindAsync(cardId, number, cancellationToken);

        public void Add(Answer answer) => inner.Add(answer);

        public async Task<bool> SaveAsync(CancellationToken cancellationToken)
        {
            if (!_waited)
            {
                _waited = true;
                await other();
                Assert.False(await inner.SaveAsync(cancellationToken));
                return false;
            }

            return await inner.SaveAsync(cancellationToken);
        }
    }
}