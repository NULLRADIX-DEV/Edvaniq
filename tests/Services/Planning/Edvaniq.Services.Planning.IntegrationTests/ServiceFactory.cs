using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Infrastructure;
using Edvaniq.Testing;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Planning.IntegrationTests;

// The test harness: the service as it runs, with a fresh MySQL database of its own that has all migrations applied,
// trusting the tokens of TestTokens instead of those of the real issuer, and sending its events through a broker inside
// the process instead of NATS. One per test class (IClassFixture).
public class ServiceFactory(MySqlTestServer mysql) : WebApplicationFactory<Program>, IAsyncLifetime
{
    public string ConnectionString { get; private set; } = "";

    // What the service logs, for the tests that look for a log line.
    public TestLogs Logs { get; } = new();

    // The calls to all other services together.
    public OutgoingCalls Calls { get; } = new();

    // Answers in place of LearningEngine.
    public LearningEngineStub LearningEngine => field ??= new(Calls);

    // Answers in place of Assessment.
    public AssessmentStub Assessment => field ??= new(Calls);

    // Answers in place of Flashcards.
    public FlashcardsStub Flashcards => field ??= new(Calls);

    public async ValueTask InitializeAsync()
    {
        ConnectionString = await mysql.CreateDatabaseAsync(InfrastructureExtensions.DatabaseName);

        // The same synchronous call the migrate step makes. Services starts the service with the new database.
        using var scope = Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<PlanningDbContext>().Database.Migrate();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        builder
            .UseSetting($"ConnectionStrings:{InfrastructureExtensions.DatabaseName}", ConnectionString)
            .UseSetting("WarmUp:Enabled", "false")
            .ConfigureTestServices(services =>
            {
                services.PostConfigureAll<JwtBearerOptions>(
                    options =>
                    {
                        options.TokenValidationParameters.ValidateIssuer = true;
                        options.TokenValidationParameters.ValidIssuer = null;
                        options.TokenValidationParameters.ValidIssuers = [TestTokens.Issuer];
                        options.TokenValidationParameters.IssuerSigningKeys = [TestTokens.SigningKey];
                    });
                services.AddInMemoryTransport();
                services.AddSingleton<ILoggerProvider>(Logs);
                services.AddHttpClient<IMasterySource, LearningEngineMastery>().ConfigurePrimaryHttpMessageHandler(LearningEngine.Handler);
                services.AddHttpClient<IQuestionPoolSource, AssessmentQuestionPools>().ConfigurePrimaryHttpMessageHandler(Assessment.Handler);
                services.AddHttpClient<IMasteryChanges, LearningEngineMasteryChanges>().ConfigurePrimaryHttpMessageHandler(LearningEngine.Handler);
                services.AddHttpClient<ISessionAnswers, AssessmentAnswers>().ConfigurePrimaryHttpMessageHandler(Assessment.Handler);
                services.AddHttpClient<ICardSource, FlashcardsDueCards>().ConfigurePrimaryHttpMessageHandler(Flashcards.Handler);
                services.AddHttpClient<ILearnedCards, FlashcardsLearnedCards>().ConfigurePrimaryHttpMessageHandler(Flashcards.Handler);
                services.AddHttpClient<IMistakeSource, AssessmentMistakes>().ConfigurePrimaryHttpMessageHandler(Assessment.Handler);
                services.AddHttpClient<IDecayedTopicSource, LearningEngineDecayedTopics>().ConfigurePrimaryHttpMessageHandler(LearningEngine.Handler);
                services.AddTestResilience();
            });
}