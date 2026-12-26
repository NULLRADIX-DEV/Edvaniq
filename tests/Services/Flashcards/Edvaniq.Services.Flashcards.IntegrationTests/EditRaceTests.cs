using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Flashcards.Contracts;
using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Services.Flashcards.Infrastructure;
using Edvaniq.Testing;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// #433: a change of a card that meets another one right before its save. The loser looks again.
public sealed class EditRaceTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private readonly string _alice = $"alice-{Guid.NewGuid():N}";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Edit_ThatLosesToAReview_StillResetsTheHistory()
    {
        var card = await AddCardAsync();
        await using var host = HostWith(() => ReviewAsync(service, card.Id, HttpStatusCode.OK));

        await EditAsync(host, card.Id);

        var stored = Stored(card.Id)!;
        Assert.Equal(("Neue Frage", null, null), (stored.Front, stored.Stability, stored.DueOn));
        Assert.Equal((1, 1, 1), (stored.ReviewCount, AnswerCount(card.Id), SentCount(card.Id)));
        Assert.Equal(1, SentCount(card.Id, typeof(ItemFlagged)));
    }

    [Fact]
    public async Task Review_ThatLosesToAnEdit_CountsOnce_AndKeepsTheNewText()
    {
        var card = await AddCardAsync();
        await using var host = HostWith(() => EditAsync(service, card.Id));

        await ReviewAsync(host, card.Id, HttpStatusCode.OK);

        var stored = Stored(card.Id)!;
        Assert.Equal("Neue Frage", stored.Front);
        Assert.NotNull(stored.DueOn);
        Assert.Equal((1, 1, 1), (stored.ReviewCount, AnswerCount(card.Id), SentCount(card.Id)));
    }

    [Fact]
    public async Task Review_ThatLosesToADelete_LeavesNothing()
    {
        var card = await AddCardAsync();
        await using var host = HostWith(() => DeleteAsync(service, card.Id));

        await ReviewAsync(host, card.Id, HttpStatusCode.NotFound);

        Assert.Null(Stored(card.Id));
        Assert.Equal((0, 0), (AnswerCount(card.Id), SentCount(card.Id)));
    }

    [Fact]
    public async Task Edit_ThatLosesToAFlag_KeepsBoth()
    {
        var card = await AddCardAsync();
        await using var host = HostWith(async () =>
        {
            using var client = ClientOf(service);
            using var response = await client.PostAsync($"/cards/{card.Id}/flag", null, Cancel);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        });

        await EditAsync(host, card.Id);

        var stored = Stored(card.Id)!;
        Assert.Equal("Neue Frage", stored.Front);
        Assert.NotNull(stored.FlaggedAt);
    }

    // Same service and database, the other change comes in right before the first save.
    private WebApplicationFactory<Program> HostWith(Func<Task> other)
    {
        var interceptor = new BeforeFirstSave(other);
        return service.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<FlashcardsDbContext>(options => options.AddInterceptors(interceptor))));
    }

    private async Task<Card> AddCardAsync()
    {
        var card = await service.AddCardAsync(_alice);
        await service.AddKnownTopicAsync(_alice, card.TopicId);
        return card;
    }

    private async Task EditAsync(WebApplicationFactory<Program> host, Guid cardId)
    {
        using var client = ClientOf(host);
        using var response = await client.PutAsJsonAsync($"/cards/{cardId}", new { front = "Neue Frage", back = "Antwort" }, Cancel);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task ReviewAsync(WebApplicationFactory<Program> host, Guid cardId, HttpStatusCode expected)
    {
        using var client = ClientOf(host);
        using var response = await client.PostAsJsonAsync($"/cards/{cardId}/reviews", new { number = 1, rating = "good", responseTimeMs = 0 }, Cancel);
        Assert.Equal(expected, response.StatusCode);
    }

    private async Task DeleteAsync(WebApplicationFactory<Program> host, Guid cardId)
    {
        using var client = ClientOf(host);
        using var response = await client.DeleteAsync($"/cards/{cardId}", Cancel);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private HttpClient ClientOf(WebApplicationFactory<Program> host)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(_alice));
        return client;
    }

    private Card? Stored(Guid cardId) => Query(db => db.Cards.IgnoreQueryFilters().AsNoTracking().SingleOrDefault(card => card.Id == cardId));

    private int AnswerCount(Guid cardId) => Query(db => db.Answers.IgnoreQueryFilters().Count(answer => answer.CardId == cardId));

    private int SentCount(Guid cardId, Type? type = null)
    {
        var subject = EventRoute.For(type ?? typeof(CardReviewed)).Subject;
        return Query(db => db.Set<OutboxMessage>().Where(message => message.Subject == subject).Select(message => message.Payload).ToList())
            .Count(payload => payload.Contains($"{cardId}", StringComparison.Ordinal));
    }

    private T Query<T>(Func<FlashcardsDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>());
    }

    private sealed class BeforeFirstSave(Func<Task> other) : SaveChangesInterceptor
    {
        private bool _done;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!_done && eventData.Context!.ChangeTracker.Entries<Card>().Any(entry => entry.State == EntityState.Modified))
            {
                _done = true;
                await other();
            }

            return result;
        }
    }
}