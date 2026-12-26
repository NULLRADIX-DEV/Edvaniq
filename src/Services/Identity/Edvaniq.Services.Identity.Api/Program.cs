using Edvaniq.BuildingBlocks.Web;
using Edvaniq.Services.Identity.Api.Accounts;
using Edvaniq.Services.Identity.Api.Exports;
using Edvaniq.Services.Identity.Api.Tokens;
using Edvaniq.Services.Identity.Application;
using Edvaniq.Services.Identity.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddTokenIssuer();
builder.AddUserTokenCheck();
builder.AddInfrastructure();
builder.Services.AddSingleton<IDeletionConfirmations, ServiceDeletionConfirmations>();

if (ExportCommand.Matches(args) || DeletionListCommand.Matches(args) || OriginCommand.Matches(args))
{
    ExportCommand.Register(builder);
}

var app = builder.Build();

// Migrating is its own step (dotnet <service>.dll migrate). A normal start never changes the database.
if (args is ["migrate"])
{
    return app.RunMigrations();
}

// Sets up a team account, run by the operator on the server. Never starts the web server.
if (AccountCommand.Matches(args))
{
    // Disposed at the end like the migrate step, so the last log lines get out.
    await using (app)
    {
        return await AccountCommand.RunAsync(app.Services, args, Console.In, Console.Out, Console.Error);
    }
}

// Makes, lists and revokes invitation codes for the operator (#245). Never starts the web server.
if (InviteCommand.Matches(args))
{
    await using (app)
    {
        return await InviteCommand.RunAsync(app.Services, args, Console.Out, Console.Error);
    }
}

// Shows the operator which services have confirmed a deletion. Never starts the web server.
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

// Signs what an export says about its files, for the operator. Never starts the web server.
if (OriginCommand.Matches(args))
{
    await using (app)
    {
        return await OriginCommand.RunAsync(app.Services, args, Console.OpenStandardInput(), Console.Out, Console.Error);
    }
}

app.MapDefaultEndpoints();
app.UseAuthentication();
app.UseAuthorization();
app.MapTokenEndpoints();
app.MapAccountEndpoints();

app.Run();

return 0;