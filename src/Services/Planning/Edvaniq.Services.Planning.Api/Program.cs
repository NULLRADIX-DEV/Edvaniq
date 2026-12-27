using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Web;
using Edvaniq.Services.Planning.Api;
using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddTokenValidation();
builder.AddInternalTokenValidation();
builder.AddWarmUp();
builder.AddInfrastructure();

// Without topics the plan asks no other service.
builder.Services.AddWarmUpQuery<TodayPlans>((plans, cancellationToken) => plans.TodayWithCardsAsync(cancellationToken));

// LearningEngine gives the mastery for the plan and a session's result, Assessment the ready question pools and a
// block's answers, all asked with the caller's own token. Only these clients hand it on.
builder.Services.AddHttpContextAccessor();
builder.Services.AddTransient<ForwardUserToken>();
builder.Services.AddHttpClient<IMasterySource, LearningEngineMastery>(client => client.BaseAddress = LearningEngineMastery.Address)
    .AddHttpMessageHandler<ForwardUserToken>();
builder.Services.AddHttpClient<IQuestionPoolSource, AssessmentQuestionPools>(client => client.BaseAddress = AssessmentQuestionPools.Address)
    .AddHttpMessageHandler<ForwardUserToken>();
builder.Services.AddHttpClient<IMasteryChanges, LearningEngineMasteryChanges>(client => client.BaseAddress = LearningEngineMastery.Address)
    .AddHttpMessageHandler<ForwardUserToken>();
builder.Services.AddHttpClient<ISessionAnswers, AssessmentAnswers>(client => client.BaseAddress = AssessmentAnswers.Address)
    .AddHttpMessageHandler<ForwardUserToken>();

// A review and a result go on without a source that takes too long.
builder.Services.AddQuickQuery<ICardSource, FlashcardsDueCards>(FlashcardsDueCards.Address);
builder.Services.AddQuickQuery<ILearnedCards, FlashcardsLearnedCards>(FlashcardsDueCards.Address);
builder.Services.AddQuickQuery<IMistakeSource, AssessmentMistakes>(AssessmentQuestionPools.Address);
builder.Services.AddQuickQuery<IDecayedTopicSource, LearningEngineDecayedTopics>(LearningEngineMastery.Address);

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

// Shows the operator who has confirmed which deletion. Never starts the web server.
if (DeletionCommand.Matches(args))
{
    await using (app)
    {
        return await DeletionCommand.RunAsync(app.Services, args, Console.Out, Console.Error);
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
app.MapPingEndpoints();
app.MapLearningGoalEndpoints();
app.MapDailyBudgetEndpoints();
app.MapPlanEndpoints();
app.MapSessionEndpoints();
app.MapActiveTimeEndpoints();
app.MapExampleEndpoints();

app.Run();

return 0;