using System.Text.Json.Serialization;

using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;

namespace Edvaniq.Services.Content.Api;

// Pasting a text and seeing where its documents stand. The owner never appears in a request or a response: it comes from
// the token, and the owner filter applies it.
internal static class DocumentEndpoints
{
    public static IEndpointRouteBuilder MapDocumentEndpoints(this IEndpointRouteBuilder app)
    {
        var documents = app.MapGroup("/documents");
        documents.MapFileUpload();

        documents.MapPost("/", async (
            PastedText request,
            ILearningGoals goal,
            IDocuments documents,
            IAiBudget budget,
            IPageQuota quota,
            IGenerationQuota generations,
            ICurrentUser user,
            TimeProvider time,
            CancellationToken cancellationToken) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (MaterialConfirmation.Check(request.Confirmation) is { } confirmation)
            {
                errors[nameof(request.Confirmation)] = [confirmation];
            }

            if (Document.CheckText(request.Text) is { } text)
            {
                errors[nameof(request.Text)] = [text];
            }

            if (Document.CheckTitle(request.Title) is { } title)
            {
                errors[nameof(request.Title)] = [title];
            }

            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            if (await BudgetRefusal.OfAsync(budget, cancellationToken) is { } refused)
            {
                return refused;
            }

            // A pasted text knows its pages already, so it doesn't wait for the worker to be turned away.
            if (await QuotaEndpoints.RefusalAsync(quota, generations, user, PageQuota.PagesOfText(request.Text!), time, cancellationToken) is { } overQuota)
            {
                return overQuota;
            }

            // The goal before the save: without Planning nothing is stored, the user just sends the text again. Without
            // learningGoalId the default goal. Someone else's goal gets the same answer as one that doesn't exist.
            LearningGoalInfo learningGoal;
            try
            {
                if (request.LearningGoalId is not { } id)
                {
                    learningGoal = await goal.GetDefaultAsync(cancellationToken);
                }
                else if (await goal.FindAsync(id, cancellationToken) is { } found)
                {
                    learningGoal = found;
                }
                else
                {
                    return Results.Problem(statusCode: StatusCodes.Status404NotFound, title: FileUploadEndpoint.GoalNotFound);
                }
            }
            catch (LearningGoalUnavailableException)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status503ServiceUnavailable,
                    title: "Der Text ließ sich gerade nicht speichern. Versuch es gleich noch einmal.");
            }

            if (await GoalFullAsync(documents, learningGoal, cancellationToken) is { } full)
            {
                return full;
            }

            Document document;
            try
            {
                document = await documents.PasteAsync(learningGoal, request.Title, request.Text!, request.Confirmation!, cancellationToken);
            }
            catch (DuplicateMaterialException duplicate)
            {
                return Duplicate(duplicate);
            }
            catch (LearningGoalDeletedException)
            {
                return Results.Problem(statusCode: StatusCodes.Status404NotFound, title: FileUploadEndpoint.GoalNotFound);
            }

            return Results.Created($"/documents/{document.Id}", DocumentResponse.From(document, time.GetUtcNow().UtcDateTime));
        });

        documents.MapGet("/", async (IDocuments documents, TimeProvider time, CancellationToken cancellationToken) =>
            (await documents.ListAsync(cancellationToken)).Select(document => DocumentResponse.From(document, time.GetUtcNow().UtcDateTime)));

        // Someone else's document and one that does not exist look the same: 404.
        documents.MapGet("/{id:guid}", async (Guid id, IDocuments documents, TimeProvider time, CancellationToken cancellationToken) =>
            await documents.FindAsync(id, cancellationToken) is { } document
                ? Results.Ok(DocumentResponse.From(document, time.GetUtcNow().UtcDateTime))
                : Results.NotFound());

        // Where each section stands (#294): its position in the text and, for a file, its first and last page.
        documents.MapGet("/{id:guid}/sections", async (Guid id, IDocuments documents, CancellationToken cancellationToken) =>
            await documents.SectionsAsync(id, cancellationToken) is { } sections
                ? Results.Ok(sections.Select(section => new SectionResponse(section.SectionId, section.Position, section.PageFrom, section.PageTo)))
                : Results.NotFound());

        // Starts the analysis of a failed document again, the worker picks it up like a new one. 202 with the document as
        // it is now, 409 if it isn't failed (any more). With the budget of the month or today's generations used up, 429
        // for any id. Pages are the worker's to check, a document charged before takes none again.
        documents.MapPost("/{id:guid}/retry", async (
            Guid id,
            IDocuments documents,
            IAiBudget budget,
            IPageQuota pages,
            IGenerationQuota generations,
            ICurrentUser user,
            TimeProvider time,
            CancellationToken cancellationToken) =>
            await BudgetRefusal.OfAsync(budget, cancellationToken)
            ?? await QuotaEndpoints.RefusalAsync(pages, generations, user, null, time, cancellationToken, askPages: false)
            ?? await documents.RetryAsync(id, cancellationToken) switch
            {
                (RetryResult.Started, { } document) => Results.Accepted($"/documents/{document.Id}", DocumentResponse.From(document, time.GetUtcNow().UtcDateTime)),
                (RetryResult.NotFound, _) => Results.NotFound(),
                _ => Results.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "Die Analyse dieses Textes läuft schon oder ist fertig."),
            });

        // Takes everything made from the document along. Someone else's is a 404 like an unknown one.
        documents.MapDelete("/{id:guid}", async (Guid id, bool? deleteOwnCards, IDocuments documents, CancellationToken cancellationToken) =>
            await documents.DeleteAsync(id, deleteOwnCards, cancellationToken) ? Results.NoContent() : Results.NotFound());

        return app;
    }

    // #530: 409 with a code for the client and the id of the document holding the material.
    internal static IResult Duplicate(DuplicateMaterialException duplicate) =>
        Results.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: DuplicateMaterialException.Title,
            extensions: new Dictionary<string, object?> { ["code"] = DuplicateMaterialException.Code, ["documentId"] = duplicate.Existing });

    // 409 with the message in title when the goal holds MaxDocumentsPerGoal already (#277), null if there is room.
    internal static async Task<IResult?> GoalFullAsync(IDocuments documents, LearningGoalInfo goal, CancellationToken cancellationToken) =>
        await documents.CountInGoalAsync(goal.Id, cancellationToken) >= Document.MaxDocumentsPerGoal
            ? Results.Problem(statusCode: StatusCodes.Status409Conflict, title: Document.GoalFull)
            : null;
}

// Confirmation is the version of the wording the user confirmed (MaterialConfirmation), a URL is just text: Content never
// fetches anything from one.
internal sealed record PastedText(string? Title, string? Text, Guid? LearningGoalId = null, string? Confirmation = null);

// Position counts from 0 in the text. The pages are the first and last the section stands on, null for pasted text.
internal sealed record SectionResponse(Guid SectionId, int Position, int? PageFrom, int? PageTo);

// Status goes out by name (Uploaded, Analyzing, Ready, Failed), the client words it. A failed document says why. Source
// says where it came from, Text or File: one from a file stays Uploaded until its text is extracted (#282). FailureCode
// names the reason on the fixed list of #283 (Unreadable, NoText, TooLarge, LimitReached, AiUnavailable, Inappropriate,
// Unknown), so a client can tell reasons apart without reading the text. Origin is material or synthetic (Origins), what
// comes from a synthetic document has no material behind it (#349).
// #285: Format is the kind of an uploaded file, Pdf, Docx, Text or Markdown, null for pasted text
internal sealed record DocumentResponse(
    Guid Id, string Title, string Status, string? FailureReason, DateTime CreatedAt, string Source, string? FailureCode, string Origin, string? Format,
    Guid? LearningGoalId, bool OffersHelp, [property: JsonIgnore] DocumentProgress Progress)
{
    public string? Step => Progress.Step;

    public bool WaitsForAi => Progress.WaitsForAi;

    public static DocumentResponse From(Document document, DateTime now) =>
        new(document.Id, document.Title, document.Status.ToString(), document.FailureReason, document.CreatedAt, SourceOf(document.IsFromFile), document.FailureCode?.ToString(),
            Origins.Name(document.Origin), document.FileFormat?.ToString(), document.LearningGoalId, DocumentFailures.OffersHelp(document.FailureReason),
            DocumentProgress.Of(document.Status, document.AnalyzedAt, document.AiOutages, document.NextAttemptAt, now));

    public static DocumentResponse From(DocumentSummary document, DateTime now) =>
        new(document.Id, document.Title, document.Status.ToString(), document.FailureReason, document.CreatedAt, SourceOf(document.IsFromFile), document.FailureCode?.ToString(),
            Origins.Name(document.Origin), document.Format?.ToString(), document.LearningGoalId, DocumentFailures.OffersHelp(document.FailureReason),
            DocumentProgress.Of(document.Status, document.AnalyzedAt, document.AiOutages, document.NextAttemptAt, now));

    private static string SourceOf(bool isFromFile) => isFromFile ? "File" : "Text";
}