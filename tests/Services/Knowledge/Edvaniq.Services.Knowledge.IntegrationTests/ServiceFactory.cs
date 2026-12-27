using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Knowledge.Infrastructure;
using Edvaniq.Testing;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Knowledge.IntegrationTests;

// The test harness: the service as it runs, with a fresh MySQL database of its own that has all migrations applied,
// trusting the tokens of TestTokens instead of those of the real issuer, and sending its events through a broker inside
// the process instead of NATS. One per test class (IClassFixture).
public class ServiceFactory(MySqlTestServer mysql) : WebApplicationFactory<Program>, IAsyncLifetime
{
    public string ConnectionString { get; private set; } = "";

    // What the service logs, for the tests that look for a log line.
    public TestLogs Logs { get; } = new();

    // Names the learning goals deleted in Planning
    public DeletedGoalsStub DeletedGoals { get; } = new("knowledge");

    public async ValueTask InitializeAsync()
    {
        ConnectionString = await mysql.CreateDatabaseAsync(InfrastructureExtensions.DatabaseName);

        // The same synchronous call the migrate step makes. Services starts the service with the new database.
        using var scope = Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>().Database.Migrate();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        builder
            .UseSetting($"ConnectionStrings:{InfrastructureExtensions.DatabaseName}", ConnectionString)
            .UseSetting("WarmUp:Enabled", "false")
            .UseSetting("services:identity-api:http:0", "http://identity-api")
            .UseSetting("services:planning-api:http:0", "http://planning-api")
            .UseSetting("InternalToken:ClientSecret", IdentityStub.ClientSecret)
            .ConfigureTestServices(services =>
            {
                // Every scheme, the internal one for Content's worker too.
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
                services.AddSingleton<ILoggerProvider>(Logs);

                // Only the tests ask for deleted goals, each in its own rounds
                services.AddHttpClient("identity").ConfigurePrimaryHttpMessageHandler(() => new IdentityStub());
                services.AddHttpClient<PlanningDeletedGoals>().ConfigurePrimaryHttpMessageHandler(() => DeletedGoals);
                services.Remove(services.Single(entry => entry.ImplementationType == typeof(DeletedLearningGoalPoll)));
            });
}