using System.Net.Http.Headers;
using System.Net.Http.Json;

using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Testing;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

public sealed class CardTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    [Fact]
    public async Task OwnCard_ComesBackWhole_EvenAtFullLength()
    {
        var owner = $"alice-{Guid.NewGuid():N}";
        var card = await service.AddCardAsync(owner, new string('ä', Card.FrontMaxLength), new string('ß', Card.BackMaxLength));
        using var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(owner));

        var found = await client.GetFromJsonAsync<CardBody>($"/cards/{card.Id}", TestContext.Current.CancellationToken);

        Assert.Equal(new CardBody(card.Id, card.TopicId, card.Front, card.Back), found);
    }

    private sealed record CardBody(Guid Id, Guid TopicId, string Front, string Back);
}