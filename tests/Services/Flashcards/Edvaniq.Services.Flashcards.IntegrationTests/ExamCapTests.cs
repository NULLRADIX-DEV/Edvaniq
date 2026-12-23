using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Services.Flashcards.Infrastructure;
using Edvaniq.SharedKernel;
using Edvaniq.Testing;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// #441: no review reaches past the exam, with Planning behind the real client. A new card rated easy waits 8 days.
public sealed class ExamCapTests(ReviewFactory service) : IClassFixture<ReviewFactory>
{
    private const int EasyDays = 8;

    private readonly string _alice = $"alice-{Guid.NewGuid():N}";
    private readonly Guid _goal = Guid.NewGuid();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private DateOnly Today => StudyDay.Of(service.Time.GetUtcNow().UtcDateTime);

    [Theory]
    [InlineData(5, 4)]
    [InlineData(2, 1)]
    [InlineData(20, EasyDays)]
    [InlineData(null, EasyDays)]
    public async Task Review_ComesBackBeforeTheExam(int? daysToExam, int expectedDays)
    {
        service.Planning.Set(_alice, _goal, daysToExam is { } days ? Today.AddDays(days) : null);
        var card = await AddCardAsync();

        Assert.Equal(Today.AddDays(expectedDays), await ReviewAsync(service, card));

        var asked = Assert.Single(service.Planning.Requests, request => request.User == _alice);
        Assert.Equal((HttpMethod.Get, $"/learning-goals/{_goal}/profile"), (asked.Method, asked.Path));
    }

    [Fact]
    public async Task NewExamDate_CountsFromTheNextReviewOn()
    {
        service.Planning.Set(_alice, _goal, Today.AddDays(5));
        var (before, after) = (await AddCardAsync(), await AddCardAsync());
        Assert.Equal(Today.AddDays(4), await ReviewAsync(service, before));

        service.Planning.Set(_alice, _goal, Today.AddDays(3));

        Assert.Equal(Today.AddDays(2), await ReviewAsync(service, after));
        Assert.Equal(Today.AddDays(4), DueOn(before));
    }

    // The goal of someone else looks like none.
    [Fact]
    public async Task UnknownGoal_IsNotCapped_AndNotLogged()
    {
        service.Planning.Set($"bob-{Guid.NewGuid():N}", _goal, Today.AddDays(5));
        var logged = Warnings().Count;

        Assert.Equal(Today.AddDays(EasyDays), await ReviewAsync(service, await AddCardAsync()));

        Assert.Equal(logged, Warnings().Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task PlanningFailing_SchedulesWithoutTheCap_AndLogsIt(HttpStatusCode status)
    {
        service.Planning.Set(_alice, _goal, Today.AddDays(5));
        service.Planning.Down(_alice, status);
        var logged = Warnings().Count;

        Assert.Equal(Today.AddDays(EasyDays), await ReviewAsync(service, await AddCardAsync()));

        Assert.Equal(logged + 1, Warnings().Count);
        Assert.Equal(
            "Planning could not be asked for the exam date, the card is scheduled without it (HttpRequestException)", Warnings()[^1].Message);
    }

    // Six tries of a second each, but all of them share the two seconds.
    [Fact]
    public async Task PlanningHanging_CostsTwoSecondsInAll_HoweverManyRetries()
    {
        service.Planning.Set(_alice, _goal, Today.AddDays(5));
        service.Planning.Hang(_alice);
        var card = await AddCardAsync();
        var logged = Warnings().Count;
        await using var host = service.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureAll<HttpStandardResilienceOptions>(options => options.Retry.MaxRetryAttempts = 5)));
        using var client = ClientOf(host);
        using var warmUp = await client.GetAsync("/cards/due", Cancel);
        var watch = Stopwatch.StartNew();

        var dueOn = await ReviewAsync(client, card);

        Assert.InRange(watch.Elapsed, PlanningExamDates.TotalTimeout - TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(4));
        Assert.Equal(Today.AddDays(EasyDays), dueOn);
        Assert.True(service.Planning.Requests.Count(request => request.User == _alice) > 1, "There was no retry.");
        Assert.Equal(logged + 1, Warnings().Count);
    }

    private async Task<Guid> AddCardAsync()
    {
        var topic = KnownTopic.Create(_alice, Guid.NewGuid(), _goal, hidden: false, Seed.Now);
        var card = Card.Create(Guid.NewGuid(), _alice, topic.TopicId, "Frage", "Antwort", Seed.Now);
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>();
        db.AddRange(topic, card);
        await db.SaveChangesAsync(Cancel);
        return card.Id;
    }

    private async Task<DateOnly?> ReviewAsync(WebApplicationFactory<Program> host, Guid card)
    {
        using var client = ClientOf(host);
        return await ReviewAsync(client, card);
    }

    private async Task<DateOnly?> ReviewAsync(HttpClient client, Guid card)
    {
        using var response = await client.PostAsJsonAsync($"/cards/{card}/reviews", new { number = 1, rating = "easy", responseTimeMs = 0 }, Cancel);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var dueOn = (await response.Content.ReadFromJsonAsync<ReviewBody>(Cancel))!.DueOn;
        Assert.Equal(dueOn, DueOn(card));
        return dueOn;
    }

    private HttpClient ClientOf(WebApplicationFactory<Program> host)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(_alice));
        return client;
    }

    private DateOnly? DueOn(Guid cardId)
    {
        using var scope = service.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>().Cards.IgnoreQueryFilters().Single(card => card.Id == cardId).DueOn;
    }

    private List<TestLogEntry> Warnings() =>
        [.. service.Logs.Entries.Where(entry => entry.Message.StartsWith("Planning could not be asked", StringComparison.Ordinal))];

    private sealed record ReviewBody(DateOnly DueOn);
}