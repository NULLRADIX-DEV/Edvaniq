using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.Services.Content.Domain;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.EventFlowTests;

// Content asks Flashcards what it has, writes more, and Flashcards takes them over
[Collection(FlowCollection.Name)]
public sealed class CardRequestFlowTests(FlowServices services) : IDisposable
{
    private readonly FlowSteps steps = new(services);

    private readonly string alice = $"alice-{Guid.NewGuid():N}";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose() => steps.Dispose();

    [Fact]
    public async Task RequestedCards_ReachTheTopic_AndEveryRoundBringsOthers()
    {
        var token = TestTokens.Create(alice);
        var topics = await steps.TopicsWithQuestionsAsync(token, alice);
        await WaitForAsync(() => topics.All(topic => FrontsOf(topic).Count > 0), "Flashcards did not take the first cards over.");
        var topic = topics.First(HasMaterial);
        var first = FrontsOf(topic);
        var questions = steps.QuestionTopics(alice).Count;
        using var content = FlowSteps.Client(services.Content.CreateClient(), token);

        var expected = first.Count;
        for (var round = 0; round < 2; round++)
        {
            using var requested = await content.PostAsync($"/topics/{topic}/cards", null, Cancel);
            Assert.Equal(HttpStatusCode.Accepted, requested.StatusCode);
            await steps.WriteCardsAsync(Cancel);
            var state = await content.GetFromJsonAsync<JsonElement>($"/topics/{topic}/cards", Cancel);
            Assert.Equal("ready", state.GetProperty("status").GetString());
            var cards = state.GetProperty("newCards").GetInt32();
            Assert.True(cards > 0);
            expected += cards;
            await WaitForAsync(() => FrontsOf(topic).Count == expected, "Flashcards did not take the new cards over.");
        }

        Assert.Equal(expected, FrontsOf(topic).Distinct().Count());
        Assert.Equal(questions, steps.QuestionTopics(alice).Count);
        Assert.All(topics.Where(id => id != topic), other => Assert.NotEmpty(FrontsOf(other)));
    }

    [Fact]
    public async Task TopicThatOnlyHoldsSubtopics_GetsMoreCardsToo()
    {
        var token = TestTokens.Create(alice);
        var topics = await steps.TopicsWithQuestionsAsync(token, alice);
        await WaitForAsync(() => topics.All(topic => FrontsOf(topic).Count > 0), "Flashcards did not take the first cards over.");
        var topic = topics.First(id => !HasMaterial(id));
        var first = FrontsOf(topic);
        using var content = FlowSteps.Client(services.Content.CreateClient(), token);

        using var requested = await content.PostAsync($"/topics/{topic}/cards", null, Cancel);
        Assert.Equal(HttpStatusCode.Accepted, requested.StatusCode);
        await steps.WriteCardsAsync(Cancel);

        await WaitForAsync(() => FrontsOf(topic).Count > first.Count, "Flashcards did not take the new cards over.");
        Assert.Equal(FrontsOf(topic).Count, FrontsOf(topic).Distinct().Count());
    }

    [Fact]
    public async Task TopicThatOnlyHoldsSubtopics_GetsASummaryOfTheirMaterial()
    {
        var token = TestTokens.Create(alice);
        var topic = (await steps.TopicsWithQuestionsAsync(token, alice)).First(id => !HasMaterial(id));
        var below = services.QueryKnowledge(db => db.TopicSections.IgnoreQueryFilters()
            .Where(section => db.Topics.IgnoreQueryFilters().Any(child => child.Id == section.TopicId && child.ParentId == topic))
            .Select(section => section.SectionId).Distinct().ToList());
        using var content = FlowSteps.Client(services.Content.CreateClient(), token);

        using var requested = await content.PostAsync($"/topics/{topic}/summaries/short", null, Cancel);
        Assert.Equal(HttpStatusCode.Accepted, requested.StatusCode);
        await steps.WriteSummariesAsync(Cancel);

        var summary = services.QueryContent(db => db.TopicSummaries.IgnoreQueryFilters().Include(item => item.Sections).AsNoTracking().Single(item => item.TopicId == topic));
        Assert.Equal(SummaryStatus.Ready, summary.Status);
        Assert.Equal(below.Order(), summary.Sections.Select(section => section.SectionId).Order());
    }

    // A topic that only holds subtopics has no sections of its own
    private bool HasMaterial(Guid topic) =>
        services.QueryKnowledge(db => db.TopicSections.IgnoreQueryFilters().Any(section => section.TopicId == topic));

    private List<string> FrontsOf(Guid topic) =>
        services.QueryFlashcards(db => db.Cards.IgnoreQueryFilters().Where(card => card.OwnerId == alice && card.TopicId == topic).Select(card => card.Front).ToList());

    private static Task WaitForAsync(Func<bool> condition, string because) => FlowSteps.WaitForAsync(() => Task.FromResult(condition()), because);
}