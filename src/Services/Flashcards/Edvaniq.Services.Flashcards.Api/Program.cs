using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Web;
using Edvaniq.Services.Flashcards.Api;
using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddTokenValidation();
builder.AddInternalTokenValidation();
builder.AddWarmUp();
builder.AddInfrastructure();

// Planning waits a second at most for these two, see /cards/due.
builder.Services.AddWarmUpQuery<ICards>((cards, cancellationToken) => cards.CountDueAsync(cancellationToken));
builder.Services.AddWarmUpQuery<CardsForToday>((today, cancellationToken) => today.CountNewCardsLeftAsync(cancellationToken));

// The user waits while we ask the other services, hence the short limits.
builder.Services.AddHttpContextAccessor();
builder.Services.AddTransient<ForwardUserToken>();
builder.Services.AddQuickQuery<IExamDates, PlanningExamDates>(PlanningExamDates.Address);
builder.Services.AddQuickQuery<IDailyMinutes, PlanningDailyMinutes>(PlanningExamDates.Address);
builder.Services.AddQuickQuery<ICompletedGoals, PlanningCompletedGoals>(PlanningExamDates.Address);
builder.Services.AddQuickQuery<ITopicMastery, LearningEngineMastery>(LearningEngineMastery.Address);
#pragma warning disable EXTEXP0001
builder.Services.AddHttpClient<ITopicSource, KnowledgeTopicSource>(client => client.BaseAddress = KnowledgeTopicSource.Address)
    .AddHttpMessageHandler<ForwardUserToken>()
    .RemoveAllResilienceHandlers()
#pragma warning restore EXTEXP0001
    .AddStandardResilienceHandler(options =>
    {
        options.TotalRequestTimeout.Timeout = KnowledgeTopicSource.TotalTimeout;
        options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(2);
        options.Retry.MaxRetryAttempts = 2;
        options.Retry.Delay = TimeSpan.FromMilliseconds(250);
        options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(10);
    });

// Assessment gives the question for a mistake card. A repeated POST only finds its own mark.
#pragma warning disable EXTEXP0001
builder.Services.AddHttpClient<IAnswerSource, AssessmentAnswerSource>(client => client.BaseAddress = AssessmentAnswerSource.Address)
    .AddHttpMessageHandler<ForwardUserToken>()
    .RemoveAllResilienceHandlers()
#pragma warning restore EXTEXP0001
    .AddStandardResilienceHandler(options =>
    {
        options.TotalRequestTimeout.Timeout = AssessmentAnswerSource.TotalTimeout;
        options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(1);
        options.Retry.MaxRetryAttempts = 2;
        options.Retry.Delay = TimeSpan.FromMilliseconds(100);
        options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(10);
    });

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

// Lists the reported cards for the operator on the server. Never starts the web server.
if (ReportCommand.Matches(args))
{
    // Disposed at the end like the migrate step, so the last log lines get out.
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
app.MapCardEndpoints();
app.MapCardListEndpoints();
app.MapCardFrontEndpoints();
app.MapReviewEndpoints();

app.Run();

return 0;