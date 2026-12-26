using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

using Edvaniq.Testing;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// Every endpoint with a user's token is listed here, a new one fails EveryEndpoint_IsInTheCheck.
public sealed class IsolationTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static IsolationCheck Check() => new IsolationCheck()
        .Exempt("GET", "/me", "Only the caller's own id from the token.")
        .Exempt("POST", "/cards", "A's topic in the body.", nameof(OtherUser_CannotUseAForeignTopicInABody))
        .Exempt("POST", "/cards/from-answer", "A's answer in the body.", nameof(OtherUser_CannotSaveAForeignAnswer))
        .Item("GET", "/cards/{id:guid}")
        .List("GET", "/cards/due")
        .List("GET", "/cards/own-counts")
        .List("GET", "/cards/counts")
        .Exempt("GET", "/cards", "A's topic in the query.", nameof(CardListTests.ForeignTopic_LooksLikeAnUnknownOne))
        .Exempt("GET", "/cards/without-topic", "The seeded card has a topic.", nameof(CardsWithoutTopicTests.OtherUser_NeitherSeesNorMovesThem))
        .Exempt("PUT", "/cards/without-topic/topic", "A's topic in the body.", nameof(CardsWithoutTopicTests.OtherUser_NeitherSeesNorMovesThem))
        .List("GET", "/cards/today")
        .Exempt("GET", "/cards/learned", "A's session in the query.", nameof(LearnedCardsTests.ForeignSession_CountsNothing))
        .Item("PUT", "/cards/{id:guid}", new { front = "Von Bob", back = "Von Bob" })
        .Item("DELETE", "/cards/{id:guid}")
        .Item("PUT", "/cards/{id:guid}/suspended")
        .Item("DELETE", "/cards/{id:guid}/suspended")
        .Item("POST", "/cards/{id:guid}/reviews", new { number = 1, rating = "good", responseTimeMs = 0 })
        .Item("POST", "/cards/{id:guid}/flag");

    [Fact]
    public void EveryEndpoint_IsInTheCheck() => Check().AssertCovers(service.Services);

    [Fact]
    public Task InternalRoutes_RefuseUsers() => IsolationCheck.InternalRoutesRefuseUsersAsync(service);

    [Fact]
    public Task OtherUser_CannotSeeTheCards() => Check().RunAsync(service, SeedAsync);

    // A foreign topic gets exactly the answer of one that doesn't exist.
    [Fact]
    public async Task OtherUser_CannotUseAForeignTopicInABody()
    {
        var topic = service.Knowledge.AddTopic($"alice-{Guid.NewGuid():N}");
        using var bob = service.CreateClient();
        bob.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create($"bob-{Guid.NewGuid():N}"));

        var foreign = await PostAsync(bob, "/cards", new { topicId = topic, front = "Frage", back = "Antwort" });
        var missing = await PostAsync(bob, "/cards", new { topicId = Guid.NewGuid(), front = "Frage", back = "Antwort" });

        Assert.Equal(HttpStatusCode.NotFound, foreign.Status);
        Assert.Equal(missing, foreign);
    }

    [Fact]
    public async Task OtherUser_CannotSaveAForeignAnswer()
    {
        var answer = service.Assessment.AddAnswer($"alice-{Guid.NewGuid():N}");
        using var bob = service.CreateClient();
        bob.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create($"bob-{Guid.NewGuid():N}"));

        var foreign = await PostAsync(bob, "/cards/from-answer", new { answerId = answer.Id });
        var missing = await PostAsync(bob, "/cards/from-answer", new { answerId = Guid.NewGuid() });

        Assert.Equal(HttpStatusCode.NotFound, foreign.Status);
        Assert.Equal(missing, foreign);
    }

    // "Alice" and "alice" are two users, the id is compared byte for byte.
    [Fact]
    public async Task OtherUser_WithTheSameNameInOtherCase_DoesNotSeeTheCard()
    {
        var id = Guid.NewGuid().ToString("N");
        var card = await service.AddCardAsync($"alice-{id}");

        Assert.Equal(HttpStatusCode.OK, await StatusAsync($"alice-{id}", card.Id));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync($"Alice-{id}", card.Id));
    }

    private async Task<OwnedResource> SeedAsync(string owner)
    {
        var card = await service.AddCardAsync(owner);
        await service.AddKnownTopicAsync(owner, card.TopicId);

        // The topic marks it, the count names no card.
        return new OwnedResource(card.Id, $"/cards/{card.Id}", $"{card.TopicId}");
    }

    // The answer without the trace, it differs on every request.
    private static async Task<(HttpStatusCode Status, string Body)> PostAsync(HttpClient client, string path, object body)
    {
        using var response = await client.PostAsJsonAsync(path, body, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        if (text.Length > 0 && JsonNode.Parse(text) is JsonObject problem)
        {
            problem.Remove("traceId");
            text = problem.ToJsonString();
        }

        return (response.StatusCode, text);
    }

    private async Task<HttpStatusCode> StatusAsync(string user, Guid card)
    {
        using var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        using var response = await client.GetAsync($"/cards/{card}", TestContext.Current.CancellationToken);
        return response.StatusCode;
    }
}