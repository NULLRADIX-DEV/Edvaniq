using System.Net;
using System.Net.Http.Headers;

using Edvaniq.Testing;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// Every endpoint with a user's token is listed here, a new one fails EveryEndpoint_IsInTheCheck.
public sealed class IsolationTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static IsolationCheck Check() => new IsolationCheck()
        .Exempt("GET", "/me", "Only the caller's own id from the token.")
        .Item("GET", "/cards/{id:guid}");

    [Fact]
    public void EveryEndpoint_IsInTheCheck() => Check().AssertCovers(service.Services);

    [Fact]
    public Task OtherUser_CannotSeeTheCards() => Check().RunAsync(service, SeedAsync);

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
        var card = await service.AddCardAsync(owner, $"Frage {Guid.NewGuid():N}");
        return new OwnedResource(card.Id, $"/cards/{card.Id}", card.Front);
    }

    private async Task<HttpStatusCode> StatusAsync(string user, Guid card)
    {
        using var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        using var response = await client.GetAsync($"/cards/{card}", TestContext.Current.CancellationToken);
        return response.StatusCode;
    }
}