using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Services.Flashcards.Infrastructure;

using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// No endpoint creates cards yet, so the tests write them to the database.
internal static class Seed
{
    public static readonly DateTime Now = new(2026, 12, 22, 9, 0, 0, DateTimeKind.Utc);

    public static async Task<Card> AddCardAsync(this ServiceFactory service, string owner, string front = "Was spaltet Licht?", string back = "Wasser")
    {
        var card = Card.Create(Guid.NewGuid(), owner, Guid.NewGuid(), front, back, Now);
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>();
        db.Cards.Add(card);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return card;
    }
}