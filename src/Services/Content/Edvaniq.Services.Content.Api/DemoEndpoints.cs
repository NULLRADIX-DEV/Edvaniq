using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Content.Application;

namespace Edvaniq.Services.Content.Api;

// The client makes the goal in Planning first, rule 4 keeps Content from doing it
internal static class DemoEndpoints
{
    public const string ResetNotAllowed = "Das Zurücksetzen des Demo-Lernziels ist für dieses Konto nicht freigeschaltet.";

    public const string Unavailable = "Das Demo-Lernziel ließ sich gerade nicht anlegen. Versuch es gleich noch einmal.";

    public static IEndpointRouteBuilder MapDemoEndpoints(this IEndpointRouteBuilder app)
    {
        var demo = app.MapGroup("/demo");

        demo.MapGet("/", async (IDemo demo, TimeProvider time, CancellationToken cancellationToken) =>
            await demo.FindAsync(cancellationToken) is { } found ? Results.Ok(DemoResponse.From(found, time.GetUtcNow().UtcDateTime)) : Results.NotFound());

        demo.MapPost("/", async (
            DemoRequest request,
            IDemo demo,
            ILearningGoals goals,
            TimeProvider time,
            CancellationToken cancellationToken) =>
        {
            try
            {
                // Planning may have deleted its goal already, the demo goes a bit later
                var existing = await demo.FindAsync(cancellationToken);
                if (existing is { Documents.Count: > 0 } && await goals.FindAsync(existing.LearningGoalId, cancellationToken) is not null)
                {
                    return Results.Ok(DemoResponse.From(existing, time.GetUtcNow().UtcDateTime));
                }

                if (request.LearningGoalId is not { } id)
                {
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["learningGoalId"] = ["Es fehlt das Lernziel."] });
                }

                if (await goals.FindAsync(id, cancellationToken) is not { } goal)
                {
                    return Results.Problem(statusCode: StatusCodes.Status404NotFound, title: FileUploadEndpoint.GoalNotFound);
                }

                var (created, made) = await demo.CreateAsync(goal, existing, cancellationToken);
                return created ? Results.Created("/demo", DemoResponse.From(made, time.GetUtcNow().UtcDateTime)) : Results.Ok(DemoResponse.From(made, time.GetUtcNow().UtcDateTime));
            }
            catch (LearningGoalDeletedException)
            {
                return Results.Problem(statusCode: StatusCodes.Status404NotFound, title: FileUploadEndpoint.GoalNotFound);
            }
            catch (LearningGoalUnavailableException)
            {
                return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: Unavailable);
            }
        });

        demo.MapDelete("/", async (IDemo demo, CancellationToken cancellationToken) =>
            await demo.DeleteAsync(cancellationToken) ? Results.NoContent() : Results.NotFound());

        // #412: the same goal again, so the plan Planning keeps for it starts over with the new topics.
        demo.MapPost("/reset", async (
            IDemo demo,
            ILearningGoals goals,
            ITestDoubleCaller caller,
            ICurrentUser user,
            IConfiguration configuration,
            TimeProvider time,
            CancellationToken cancellationToken) =>
        {
            if (!MayReset(caller, user, configuration))
            {
                return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: ResetNotAllowed);
            }

            if (await demo.FindAsync(cancellationToken) is not { } existing)
            {
                return Results.NotFound();
            }

            try
            {
                if (await goals.FindAsync(existing.LearningGoalId, cancellationToken) is not { } goal)
                {
                    return Results.Problem(statusCode: StatusCodes.Status404NotFound, title: FileUploadEndpoint.GoalNotFound);
                }

                return Results.Ok(DemoResponse.From(await demo.ResetAsync(goal, cancellationToken), time.GetUtcNow().UtcDateTime));
            }
            catch (LearningGoalDeletedException)
            {
                return Results.Problem(statusCode: StatusCodes.Status404NotFound, title: FileUploadEndpoint.GoalNotFound);
            }
            catch (LearningGoalUnavailableException)
            {
                return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: Unavailable);
            }
        });

        return app;
    }

    // Only for presentations, everybody else deletes the demo and makes a new one
    private static bool MayReset(ITestDoubleCaller caller, ICurrentUser user, IConfiguration configuration) =>
        caller.UsesTestDouble || (configuration.GetSection("Demo:Accounts").Get<string[]>() ?? []).Contains(user.Id, StringComparer.Ordinal);
}

internal sealed record DemoRequest(Guid? LearningGoalId);

// The documents come in the order of the material
internal sealed record DemoResponse(Guid LearningGoalId, IReadOnlyList<DocumentResponse> Documents, DemoMaterialResponse Material)
{
    public static DemoResponse From(DemoState demo, DateTime now) => new(
        demo.LearningGoalId,
        [.. demo.Documents.Select(document => DocumentResponse.From(document, now))],
        new DemoMaterialResponse(DemoMaterial.Author, DemoMaterial.License));
}

internal sealed record DemoMaterialResponse(string Author, string License);