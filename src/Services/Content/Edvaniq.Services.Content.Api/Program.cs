using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Web;
using Edvaniq.Services.Content.Api;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddTokenValidation();
builder.AddInternalTokenValidation();
builder.AddWarmUp();
builder.AddInfrastructure();

// Planning gives every pasted text the user's default learning goal, asked with the caller's own token. The user waits
// at the button meanwhile: three tries of 2 s at most, and after 8 s the answer is 503 whatever happens.
builder.Services.AddHttpContextAccessor();
builder.Services.AddTransient<ForwardUserToken>();
builder.Services.AddScoped<ITestDoubleCaller, TestDoubleCaller>();

// Swaps the default resilience for shorter limits. Removing it is still marked experimental, the test with a hanging
// Planning (PlanningDown_AnswersWithin10Seconds) notices if it stops working.
#pragma warning disable EXTEXP0001
builder.Services.AddHttpClient<ILearningGoals, PlanningLearningGoals>(client => client.BaseAddress = PlanningLearningGoals.Address)
    .AddHttpMessageHandler<ForwardUserToken>()
    .RemoveAllResilienceHandlers()
#pragma warning restore EXTEXP0001
    .AddStandardResilienceHandler(options =>
    {
        options.TotalRequestTimeout.Timeout = PlanningLearningGoals.TotalTimeout;
        options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(2);
        options.Retry.MaxRetryAttempts = 2;
        options.Retry.Delay = TimeSpan.FromMilliseconds(250);
        options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(10);
    });

// Knowledge names the sections of a topic for its summary (#344), asked with the caller's own token like Planning.
#pragma warning disable EXTEXP0001
builder.Services.AddHttpClient<ITopicMaterial, KnowledgeTopicMaterial>(client => client.BaseAddress = KnowledgeTopics.Address)
    .AddHttpMessageHandler<ForwardUserToken>()
    .RemoveAllResilienceHandlers()
#pragma warning restore EXTEXP0001
    .AddStandardResilienceHandler(options =>
    {
        options.TotalRequestTimeout.Timeout = PlanningLearningGoals.TotalTimeout;
        options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(2);
        options.Retry.MaxRetryAttempts = 2;
        options.Retry.Delay = TimeSpan.FromMilliseconds(250);
        options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(10);
    });

if (DocumentCommand.Matches(args))
{
    DocumentCommand.Register(builder.Services);
}

if (ReportCommand.Matches(args))
{
    ReportCommand.Register(builder.Services);
}

if (ExportCommand.Matches(args) || DeletionListCommand.Matches(args))
{
    ExportCommand.Register(builder);
}

var app = builder.Build();

// Migrating is its own step (dotnet <service>.dll migrate). A normal start never changes the database.
if (args is ["migrate"])
{
    return app.RunMigrations();
}

// Deletes a document for the operator on the server. Never starts the web server.
if (DocumentCommand.Matches(args))
{
    // Disposed at the end like the migrate step, so the last log lines get out.
    await using (app)
    {
        return await DocumentCommand.RunAsync(app.Services, args, Console.Out, Console.Error);
    }
}

// Pauses or resumes every AI call of Content for the operator on the server. Never starts the web server.
if (AiCommand.Matches(args))
{
    await using (app)
    {
        return await AiCommand.RunAsync(app.Services, args, Console.Out, Console.Error);
    }
}

// Lists the reported summaries for the operator on the server. Never starts the web server.
if (ReportCommand.Matches(args))
{
    await using (app)
    {
        return await ReportCommand.RunAsync(app.Services, args, Console.Out, Console.Error);
    }
}

// Repeats deletions after a restore, for the operator. Never starts the web server.
if (DeletionListCommand.Matches(args))
{
    await using (app)
    {
        return await DeletionListCommand.RunAsync(app.Services, args, Console.In, Console.Out, Console.Error);
    }
}

// The operator's export of one user. Never starts the web server.
if (ExportCommand.Matches(args))
{
    await using (app)
    {
        return ExportCommand.Run(app.Services, args, Console.OpenStandardOutput(), Console.Error);
    }
}

// Errors become problems that name the trace. First, so they wrap health and the token check too.
app.UseProblems();

// Health first, then the token check: health must answer without a token. Called by hand, the two run after it,
// otherwise ASP.NET Core puts them in front of the whole pipeline.
app.MapDefaultEndpoints();
app.UseAuthentication();
app.UseAuthorization();

// Who the token says the caller is. Smoke test for the token check, ignores any user id in the request.
app.MapGet("/me", (ICurrentUser user) => new { user.Id });
app.MapDeletedUserStatus();
app.MapDocumentEndpoints();
app.MapQuotaEndpoints();
app.MapSummaryEndpoints();
app.MapCardRequestEndpoints();
app.MapOutlineEndpoints();
app.MapDemoEndpoints();
app.MapSourceEndpoints();
app.MapAiProviderEndpoints();

app.Run();

return 0;