using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Assessment.Infrastructure;
using Edvaniq.Services.Content.Infrastructure;
using Edvaniq.Services.Flashcards.Infrastructure;
using Edvaniq.Services.Identity.Domain;
using Edvaniq.Services.Knowledge.Infrastructure;
using Edvaniq.Services.LearningEngine.Infrastructure;
using Edvaniq.Services.Planning.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Edvaniq.EventFlowTests;

// #535: the real Identity asks all six services at their real endpoints.
[Collection(FlowCollection.Name)]
public sealed class DeletionStatusFlowTests(FlowServices services, BrowserServices browsers) : IClassFixture<BrowserServices>
{
    private static readonly string[] Everyone = ["assessment", "content", "flashcards", "knowledge", "learningengine", "planning"];

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact(Timeout = 120_000)]
    public async Task DeletedAccount_IsOpenUntilEveryServiceHasSwept()
    {
        var name = $"team{Guid.NewGuid():N}"[..20];
        var userId = await browsers.CreateTestDoubleAsync(name, "Lernen-mit-Plan-2026", Cancel);
        await browsers.TrackDeletionsAsync(TestContext.Current.CancellationToken);
        await browsers.DeleteAccountAsync(name, Cancel);
        var hash = DeletedUser.HashOf(userId);

        Assert.Equal(Everyone, Operation().Confirmations.Select(item => item.Service).Order(StringComparer.Ordinal));
        await FlowServices.WaitForAsync(
            () => Task.FromResult(KnownBy(hash) == Everyone.Length), () => "Not every service took the deletion.", TimeSpan.FromSeconds(60));
        await browsers.TrackDeletionsAsync(Cancel);
        Assert.All(Operation().Confirmations, item => Assert.Null(item.ConfirmedAt));

        await SweepAsync<PlanningDbContext>(services.Planning.Services);
        await SweepAsync<ContentDbContext>(services.Content.Services);
        await SweepAsync<KnowledgeDbContext>(services.Knowledge.Services);
        await SweepAsync<AssessmentDbContext>(services.Assessment.Services);
        await SweepAsync<FlashcardsDbContext>(services.Flashcards.Services);
        await browsers.TrackDeletionsAsync(Cancel);
        Assert.Equal(["learningengine"], Operation().Confirmations.Where(item => item.ConfirmedAt is null).Select(item => item.Service));
        Assert.Null(Operation().CompletedAt);

        await SweepAsync<LearningEngineDbContext>(services.LearningEngine.Services);
        await browsers.TrackDeletionsAsync(Cancel);
        Assert.NotNull(Operation().CompletedAt);
        Assert.Null(Operation().UserId);
    }

    private DeletionOperation Operation() =>
        browsers.QueryIdentity(db => db.DeletionOperations.Include(operation => operation.Confirmations).AsNoTracking().Single());

    private int KnownBy(string hash) =>
        new[]
        {
            services.QueryPlanning(db => Knows(db, hash)),
            services.QueryContent(db => Knows(db, hash)),
            services.QueryKnowledge(db => Knows(db, hash)),
            services.QueryAssessment(db => Knows(db, hash)),
            services.QueryFlashcards(db => Knows(db, hash)),
            services.QueryLearningEngine(db => Knows(db, hash)),
        }.Count(knows => knows);

    private static bool Knows(DbContext db, string hash) => db.Set<DeletedUser>().Any(user => user.Hash == hash);

    // The hosted sweep would come after two minutes.
    private static async Task SweepAsync<TContext>(IServiceProvider host) where TContext : ServiceDbContext
    {
        var options = host.GetRequiredService<IOptions<MessagingOptions>>().Value;
        var usual = options.DeletedUserSweepAfter;
        options.DeletedUserSweepAfter = TimeSpan.Zero;
        try
        {
            await host.GetServices<IHostedService>().OfType<DeletedUserSweep<TContext>>().Single().RunOnceAsync(Cancel);
        }
        finally
        {
            options.DeletedUserSweepAfter = usual;
        }
    }
}