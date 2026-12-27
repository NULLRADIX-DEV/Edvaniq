using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Infrastructure;
using Edvaniq.Testing;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// The test harness: the service as it runs, with a fresh MySQL database of its own that has all migrations applied,
// trusting the tokens of TestTokens instead of those of the real issuer, and sending its events through a broker inside
// the process instead of NATS. One per test class (IClassFixture).
public class ServiceFactory(MySqlTestServer mysql) : WebApplicationFactory<Program>, IAsyncLifetime
{
    public string ConnectionString { get; private set; } = "";

    // Knowledge, behind the real client.
    public KnowledgeStub Knowledge { get; } = new();

    // Assessment, behind the real client.
    public AssessmentStub Assessment { get; } = new();

    // Planning, behind the real client. Without a goal it answers 404 and nothing is capped.
    public PlanningStub Planning { get; } = new();

    // LearningEngine, behind the real client. Knows no topic until a test sets one.
    public LearningEngineStub LearningEngine { get; } = new();

    // What the service logs, for the tests that look for a log line.
    public TestLogs Logs { get; } = new();

    public async ValueTask InitializeAsync()
    {
        ConnectionString = await mysql.CreateDatabaseAsync(InfrastructureExtensions.DatabaseName);

        // The same synchronous call the migrate step makes. Services starts the service with the new database.
        using var scope = Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>().Database.Migrate();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        builder
            .UseSetting($"ConnectionStrings:{InfrastructureExtensions.DatabaseName}", ConnectionString)
            .UseSetting("WarmUp:Enabled", "false")
            .UseSetting("services:knowledge-api:http:0", "http://knowledge-api")
            .UseSetting("services:assessment-api:http:0", "http://assessment-api")
            .UseSetting("services:planning-api:http:0", "http://planning-api")
            .UseSetting("services:learningengine-api:http:0", "http://learningengine-api")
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
                services.AddTestResilience();
                services.AddHttpClient<ITopicSource, KnowledgeTopicSource>().ConfigurePrimaryHttpMessageHandler(() => Knowledge);
                services.AddHttpClient<IAnswerSource, AssessmentAnswerSource>().ConfigurePrimaryHttpMessageHandler(() => Assessment);
                services.AddHttpClient<IExamDates, PlanningExamDates>().ConfigurePrimaryHttpMessageHandler(() => Planning);
                services.AddHttpClient<IDailyMinutes, PlanningDailyMinutes>().ConfigurePrimaryHttpMessageHandler(() => Planning);
                services.AddHttpClient<ICompletedGoals, PlanningCompletedGoals>().ConfigurePrimaryHttpMessageHandler(() => Planning);
                services.AddHttpClient<ITopicMastery, LearningEngineMastery>().ConfigurePrimaryHttpMessageHandler(() => LearningEngine);
                services.AddSingleton<ILoggerProvider>(Logs);
            });
}