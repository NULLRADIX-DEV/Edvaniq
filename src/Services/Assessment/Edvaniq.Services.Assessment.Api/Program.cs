using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Web;
using Edvaniq.Services.Assessment.Api;
using Edvaniq.Services.Assessment.Application;
using Edvaniq.Services.Assessment.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddTokenValidation();
builder.AddInternalTokenValidation();
builder.AddWarmUp();
builder.AddInfrastructure();

// LearningEngine names the weaknesses for their quiz (#387), asked with the caller's own token.
builder.Services.AddHttpContextAccessor();
builder.Services.AddTransient<ForwardUserToken>();
builder.Services.AddHttpClient<IWeaknesses, LearningEngineWeaknesses>(client => client.BaseAddress = LearningEngineWeaknesses.Address)
    .AddHttpMessageHandler<ForwardUserToken>();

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

// Lists the reported questions for the operator on the server. Never starts the web server.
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
app.MapAttemptEndpoints();
app.MapQuestionPoolEndpoints();
app.MapQuizEndpoints();
app.MapPlacementQuizEndpoints();
app.MapAnswerEndpoints();
app.MapQuestionEndpoints();

app.Run();

return 0;