using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Flashcards.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Flashcards.Infrastructure;

// The service's own database. ServiceDbContext limits every entity that belongs to a user to the current user. Every
// change to the model needs a migration (docs/service-internals.md#datenbank-und-migrationen).
public sealed class FlashcardsDbContext(DbContextOptions<FlashcardsDbContext> options, ICurrentUser currentUser)
    : ServiceDbContext(options, currentUser)
{
    public DbSet<Card> Cards => Set<Card>();

    protected override void ConfigureModel(ModelBuilder modelBuilder)
    {
        var card = modelBuilder.Entity<Card>();
        card.Property(entry => entry.Id).ValueGeneratedNever();
        card.Property(entry => entry.Front).HasMaxLength(Card.FrontMaxLength);
        card.Property(entry => entry.Back).HasMaxLength(Card.BackMaxLength);
    }
}