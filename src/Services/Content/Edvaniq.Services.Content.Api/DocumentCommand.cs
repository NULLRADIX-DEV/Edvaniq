using System.Globalization;

using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Infrastructure;

namespace Edvaniq.Services.Content.Api;

// dotnet Edvaniq.Services.Content.Api.dll document delete <id> (or reopen <id>, below), run by the operator on the server.
// Deletes the document exactly as its owner would with DELETE /documents/{id}: file, sections and pools go, DocumentDeleted
// goes into the outbox in the same save and the running content-api sends it. There is no HTTP way to this, the command
// acts as the owner instead of skipping the owner filter. Prints only the document id, never the owner.
internal static partial class DocumentCommand
{
    public const int Ok = 0;
    public const int Failed = 1;
    public const int Invalid = 2;
    public const int Refused = 3;

    public static bool Matches(string[] args) => args is ["document", ..];

    // Program calls this only when the command runs, so the web app never gets an operator user.
    public static void Register(IServiceCollection services)
    {
        services.AddScoped<OperatorUser>();
        services.AddScoped<ICurrentUser>(provider => provider.GetRequiredService<OperatorUser>());
        services.AddDocumentOwners();
        services.AddRejectedDocuments();
    }

    public static async Task<int> RunAsync(IServiceProvider services, string[] args, TextWriter output, TextWriter error)
    {
        if (args is ["document", "rejected", var title] && !string.IsNullOrWhiteSpace(title) && !Guid.TryParse(title, out _))
        {
            return await RejectedAsync(services, rejected => ListAsync(rejected, title, output), error);
        }

        if (args is not ["document", "delete" or "reopen" or "rejected" or "release", var text] || !Guid.TryParse(text, out var id))
        {
            await error.WriteLineAsync(
                "Usage: document delete <id>, document reopen <id>, document rejected <title or id> or document release <id>, the id of the document as a GUID.");
            return Invalid;
        }

        if (args[1] is "rejected" or "release")
        {
            return await RejectedAsync(
                services, rejected => args[1] == "release" ? ReleaseAsync(rejected, id, output) : ShowAsync(rejected, id, output), error);
        }

        if (args[1] == "reopen")
        {
            return await ReopenAsync(services, id, output, error);
        }

        try
        {
            using var scope = services.CreateScope();
            var owner = await scope.ServiceProvider.GetRequiredService<IDocumentOwners>().OwnerOfAsync(id, CancellationToken.None);
            var deleted = owner is not null && await DeleteAsAsync(scope.ServiceProvider, owner, id);
            await output.WriteLineAsync($"{(deleted ? "deleted" : "no document")} {id:D}");
            return Ok;
        }
        catch (Exception exception)
        {
            LogFailed(services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DocumentCommand)), exception);
            await error.WriteLineAsync("Deleting the document failed, see the log above.");
            return Failed;
        }
    }

    // document reopen <id> (#1018): a ready document waits for its questions again, the running worker adds the missing
    // ones. Anything but a ready document of some user is refused with exit code 3, nothing changes.
    private static async Task<int> ReopenAsync(IServiceProvider services, Guid id, TextWriter output, TextWriter error)
    {
        try
        {
            using var scope = services.CreateScope();
            var owner = await scope.ServiceProvider.GetRequiredService<IDocumentOwners>().OwnerOfAsync(id, CancellationToken.None);
            var result = ReopenResult.NotFound;
            if (owner is not null)
            {
                scope.ServiceProvider.GetRequiredService<OperatorUser>().ActAs(owner);
                result = await scope.ServiceProvider.GetRequiredService<IDocuments>().ReopenAsync(id, CancellationToken.None);
            }

            await output.WriteLineAsync(result switch
            {
                ReopenResult.Reopened => $"reopened {id:D}",
                ReopenResult.NotReady => $"not ready {id:D}",
                _ => $"no document {id:D}",
            });
            return result == ReopenResult.Reopened ? Ok : Refused;
        }
        catch (Exception exception)
        {
            LogReopenFailed(services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DocumentCommand)), exception);
            await error.WriteLineAsync("Reopening the document failed, see the log above.");
            return Failed;
        }
    }

    // Never print the owner or the title here (#1285)
    private static async Task<int> RejectedAsync(IServiceProvider services, Func<IRejectedDocuments, Task<int>> run, TextWriter error)
    {
        try
        {
            using var scope = services.CreateScope();
            return await run(scope.ServiceProvider.GetRequiredService<IRejectedDocuments>());
        }
        catch (Exception exception)
        {
            LogRejectedFailed(services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DocumentCommand)), exception);
            await error.WriteLineAsync("The command failed, see the log above.");
            return Failed;
        }
    }

    private static async Task<int> ListAsync(IRejectedDocuments rejected, string title, TextWriter output)
    {
        var found = await rejected.FindAsync(title.Trim(), CancellationToken.None);
        await output.WriteLineAsync($"rejected documents: {found.Count}");
        foreach (var document in found)
        {
            await output.WriteLineAsync(HeadOf(document));
        }

        return Ok;
    }

    private static async Task<int> ShowAsync(IRejectedDocuments rejected, Guid id, TextWriter output)
    {
        if (await rejected.FindAsync(id, CancellationToken.None) is not { } document)
        {
            await output.WriteLineAsync($"not rejected {id:D}");
            return Refused;
        }

        await output.WriteLineAsync(HeadOf(document));
        foreach (var line in document.Text?.Split('\n') ?? [])
        {
            await output.WriteLineAsync($"  {ReportCommand.Line(line)}");
        }

        return document.Locked ? Refused : Ok;
    }

    private static async Task<int> ReleaseAsync(IRejectedDocuments rejected, Guid id, TextWriter output)
    {
        var result = await rejected.ReleaseAsync(id, CancellationToken.None);
        await output.WriteLineAsync(result switch
        {
            ReleaseResult.Released => $"released {id:D}",
            ReleaseResult.Locked => $"locked {id:D}",
            _ => $"not rejected {id:D}",
        });
        return result == ReleaseResult.Released ? Ok : Refused;
    }

    private static string HeadOf(RejectedDocument document) =>
        $"{document.Id:D} from {document.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} UTC, {(document.Locked ? "locked" : document.Reason)}";

    private static Task<bool> DeleteAsAsync(IServiceProvider scope, string owner, Guid id)
    {
        scope.GetRequiredService<OperatorUser>().ActAs(owner);
        return scope.GetRequiredService<IDocuments>().DeleteAsync(id, deleteOwnCards: null, CancellationToken.None);
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "Deleting the document failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Critical, Message = "The command for rejected documents failed")]
    private static partial void LogRejectedFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Reopening the document failed")]
    private static partial void LogReopenFailed(ILogger logger, Exception exception);
}

// The user the command acts as. Until it knows the owner, every query under the owner filter fails.
internal sealed class OperatorUser : ICurrentUser
{
    private string? id;

    public string Id => id ?? throw new InvalidOperationException("The command has not looked up the owner yet.");

    public void ActAs(string owner) => id = owner;
}