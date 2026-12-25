using Edvaniq.Services.Flashcards.Api;
using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.Services.Flashcards.Infrastructure;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// Straight into the database, without asking Knowledge for the topic.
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

    public static async Task<Card> AddGeneratedCardAsync(
        this ServiceFactory service, string owner, string front = "Was spaltet Licht?", string back = "Wasser", string? changedFront = null)
    {
        var source = new CardSource(Guid.NewGuid(), Guid.NewGuid(), "simulated", "questions-9");
        var card = Card.CreateGenerated(Guid.NewGuid(), owner, Guid.NewGuid(), front, back, source, Now);
        if (changedFront is not null)
        {
            card.ChangeText(changedFront, back);
        }

        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>();
        db.Cards.Add(card);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return card;
    }

    public static async Task<Card> AddMistakeCardAsync(this ServiceFactory service, string owner, string front, string back, string explanation)
    {
        var source = new CardSource(Guid.NewGuid(), Guid.NewGuid(), "simulated", "questions-9");
        var card = Card.CreateMistake(owner, Guid.NewGuid(), Guid.NewGuid(), front, back, explanation, source, Now);
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>();
        db.Cards.Add(card);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return card;
    }

    // The service as the command builds it: same database, plus what ReportCommand.Register adds.
    public static async Task<(int ExitCode, string Output, string Error)> RunReportsAsync(this ServiceFactory service, params string[] args)
    {
        await using var host = service.WithWebHostBuilder(builder => builder.ConfigureTestServices(ReportCommand.Register));
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = await ReportCommand.RunAsync(host.Services, args, output, error);
        return (exitCode, output.ToString(), error.ToString());
    }

    public static async Task AddReportDecisionAsync(this ServiceFactory service, string owner)
    {
        var card = Card.Create(Guid.NewGuid(), owner, Guid.NewGuid(), "Was spaltet Licht?", "Wasser", Now);
        card.Flag(Now);
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>();
        db.ReportDecisions.Add(ReportDecision.Of(card, ReportVerdict.Deleted, DateTime.UtcNow));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    public static async Task AddDeletedDocumentAsync(this ServiceFactory service, string owner)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>();
        db.DeletedDocuments.Add(DeletedDocument.Of(owner, Guid.NewGuid(), Now));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    public static async Task AddDeletedTopicAsync(this ServiceFactory service, string owner, DateTime? deletedAt = null)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>();
        db.DeletedTopics.Add(DeletedTopic.Of(owner, Guid.NewGuid(), deletedAt ?? Now));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    public static async Task AddAnswerAsync(this ServiceFactory service, string owner)
    {
        var card = Card.Create(Guid.NewGuid(), owner, Guid.NewGuid(), "Was spaltet Licht?", "Wasser", Now);
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>();
        db.Cards.Add(card);
        db.Answers.Add(Answer.Give(card, CardRating.Good, 1200, null, Now));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    public static async Task<IReadOnlyList<Card>> AddPairAsync(this ServiceFactory service, string owner)
    {
        var pair = Card.CreateBothDirections(owner, Guid.NewGuid(), "Prisma", "prism", Now);
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>();
        db.Cards.AddRange(pair);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return pair;
    }

    public static async Task AddKnownTopicAsync(this ServiceFactory service, string owner, Guid? topicId = null)
    {
        var goal = Guid.NewGuid();
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>();
        db.KnownTopics.Add(KnownTopic.Create(owner, topicId ?? Guid.NewGuid(), goal, hidden: false, Now));
        db.TopicsSnapshots.Add(TopicsSnapshot.Create(owner, goal, Now));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }
}