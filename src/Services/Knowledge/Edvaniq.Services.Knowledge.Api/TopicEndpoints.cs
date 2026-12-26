using Edvaniq.Services.Knowledge.Application;
using Edvaniq.Services.Knowledge.Domain;

namespace Edvaniq.Services.Knowledge.Api;

// Seeing and editing the user's topics: renaming, adding on two levels, hiding and showing again. The owner never appears
// in a request or a response: it comes from the token, and the owner filter applies it.
internal static class TopicEndpoints
{
    public static IEndpointRouteBuilder MapTopicEndpoints(this IEndpointRouteBuilder app)
    {
        var topics = app.MapGroup("/topics");

        // Hidden topics only on request, for bringing one back.
        topics.MapGet("/", async (Guid? learningGoalId, bool? includeHidden, ITopics topics, CancellationToken cancellationToken) =>
            TopicTreeResponse.From(await topics.ListAsync(learningGoalId, cancellationToken), includeHidden ?? false));

        // Someone else's topic and one that does not exist look the same: 404. A hidden one is there, with hidden: true.
        topics.MapGet("/{id:guid}", async (Guid id, ITopics topics, CancellationToken cancellationToken) =>
            await topics.FindAsync(id, cancellationToken) is { } topic
                ? Results.Ok(await TopicResponse.FromAsync(topic, topics, cancellationToken))
                : Results.NotFound());

        // The key terms of the topic (#292), each with its definition quoted from the material and where it stands. A
        // hidden topic gives its terms too, like the topic itself; someone else's or none at all: 404.
        topics.MapGet("/{id:guid}/terms", async (Guid id, ITopics topics, CancellationToken cancellationToken) =>
            await topics.TermsAsync(id, cancellationToken) is { } terms
                ? Results.Ok(terms.Select(term => new KeyTermResponse(term.Term, term.Definition, term.DocumentId, term.SectionId)))
                : Results.NotFound());

        // The sections that are the topic's material (#294). Where they stand and on which page only Content knows, the
        // client asks it per document. Hidden like /terms, someone else's or none at all: 404.
        topics.MapGet("/{id:guid}/sections", async (Guid id, ITopics topics, CancellationToken cancellationToken, bool orSubtopics = false) =>
            await topics.SectionsAsync(id, orSubtopics, cancellationToken) is { } sections
                ? Results.Ok(sections.Select(section => new TopicSectionResponse(section.DocumentId, section.SectionId)))
                : Results.NotFound());

        topics.MapPost("/", async (NewTopic request, ITopics topics, IServiceScopeFactory scopes, CancellationToken cancellationToken) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (Topic.CheckName(request.Name) is { } nameError)
            {
                errors[nameof(request.Name)] = [nameError];
            }

            // Exactly one of the two: a subtopic belongs to the learning goal of its topic.
            if ((request.ParentId is null) == (request.LearningGoalId is null || request.LearningGoalId == Guid.Empty))
            {
                errors[nameof(request.LearningGoalId)] = ["Gib entweder ein Lernziel oder ein übergeordnetes Thema an."];
            }

            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            var added = await TopicChange.RunAsync(
                scopes, (fresh, token) => fresh.AddAsync(request.LearningGoalId ?? Guid.Empty, request.ParentId, request.Name!, token), cancellationToken);
            return added.Topic is { } topic
                ? Results.Created($"/topics/{topic.Id}", await TopicResponse.FromAsync(topic, topics, cancellationToken))
                : Failure(added.Error);
        });

        topics.MapPatch("/{id:guid}", async (Guid id, RenamedTopic request, ITopics topics, IServiceScopeFactory scopes, CancellationToken cancellationToken) =>
        {
            if (Topic.CheckName(request.Name) is { } error)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { [nameof(request.Name)] = [error] });
            }

            var renamed = await TopicChange.RunAsync(scopes, (fresh, token) => fresh.RenameAsync(id, request.Name!, token), cancellationToken);
            return renamed.Topic is { } topic
                ? Results.Ok(await TopicResponse.FromAsync(topic, topics, cancellationToken))
                : Failure(renamed.Error);
        });

        // Hiding takes the subtopics along, showing brings them back in their own state. Both may be repeated.
        topics.MapPut("/{id:guid}/hidden", (Guid id, ITopics topics, IServiceScopeFactory scopes, CancellationToken cancellationToken) =>
            SetHiddenAsync(id, true, topics, scopes, cancellationToken));
        topics.MapDelete("/{id:guid}/hidden", (Guid id, ITopics topics, IServiceScopeFactory scopes, CancellationToken cancellationToken) =>
            SetHiddenAsync(id, false, topics, scopes, cancellationToken));

        return app;
    }

    private static async Task<IResult> SetHiddenAsync(Guid id, bool hidden, ITopics topics, IServiceScopeFactory scopes, CancellationToken cancellationToken)
    {
        var changed = await TopicChange.RunAsync(scopes, (fresh, token) => fresh.SetHiddenAsync(id, hidden, token), cancellationToken);
        return changed.Topic is { } topic
            ? Results.Ok(await TopicResponse.FromAsync(topic, topics, cancellationToken))
            : Failure(changed.Error);
    }

    // The messages name no other topic, only what the user can do. Clients tell the conflicts apart by code, never by the
    // text.
    private static IResult Failure(TopicError error) => error switch
    {
        TopicError.NameTaken => Conflict("nameTaken", "Ein Thema mit diesem Namen gibt es hier schon, auch wenn es ausgeblendet ist."),
        TopicError.ParentHidden => Conflict("parentHidden", "Das übergeordnete Thema ist ausgeblendet. Blende zuerst das übergeordnete Thema ein."),
        TopicError.Busy => Conflict("busy", "Die Themen wurden gerade geändert. Versuch es noch einmal."),
        TopicError.ParentIsSubtopic => Results.ValidationProblem(new Dictionary<string, string[]>
        {
            [nameof(NewTopic.ParentId)] = ["Ein Unterthema hat keine Unterthemen. Themen haben zwei Ebenen."],
        }),
        _ => Results.NotFound(),
    };

    private static IResult Conflict(string code, string detail) =>
        Results.Problem(statusCode: StatusCodes.Status409Conflict, detail: detail, extensions: new Dictionary<string, object?> { ["code"] = code });
}

internal sealed record RenamedTopic(string? Name);

// SectionId is Content's section of the document DocumentId that the definition quotes.
internal sealed record KeyTermResponse(string Term, string Definition, Guid DocumentId, Guid SectionId);

// SectionId is Content's section of the document DocumentId.
internal sealed record TopicSectionResponse(Guid DocumentId, Guid SectionId);

internal sealed record NewTopic(string? Name, Guid? LearningGoalId, Guid? ParentId);

// DocumentId and Position name the analysis the topic came from, the client shows which topics a document brought. Hidden
// also for a subtopic whose topic is hidden.
internal sealed record TopicResponse(Guid Id, Guid LearningGoalId, Guid? ParentId, string Name, Guid? DocumentId, int Position, bool Hidden)
{
    public static async Task<TopicResponse> FromAsync(Topic topic, ITopics topics, CancellationToken cancellationToken)
    {
        var parent = topic.ParentId is { } parentId ? await topics.FindAsync(parentId, cancellationToken) : null;
        return new(topic.Id, topic.LearningGoalId, topic.ParentId, topic.Name, topic.DocumentId, topic.Position, topic.IsHiddenUnder(parent));
    }
}

// A topic of the upper level with its subtopics.
internal sealed record TopicTreeResponse(
    Guid Id, Guid LearningGoalId, string Name, Guid? DocumentId, int Position, bool Hidden, IReadOnlyList<SubtopicResponse> Subtopics)
{
    // Keeps the order of the list on both levels. Without hidden ones a hidden topic goes with all its subtopics.
    public static IEnumerable<TopicTreeResponse> From(IReadOnlyList<Topic> topics, bool includeHidden)
    {
        var subtopics = topics.Where(topic => topic.IsSubtopic).ToLookup(topic => topic.ParentId);

        return topics
            .Where(topic => !topic.IsSubtopic && (includeHidden || !topic.Hidden))
            .Select(topic => new TopicTreeResponse(
                topic.Id,
                topic.LearningGoalId,
                topic.Name,
                topic.DocumentId,
                topic.Position,
                topic.Hidden,
                [.. subtopics[topic.Id]
                    .Where(subtopic => includeHidden || !subtopic.Hidden)
                    .Select(subtopic => new SubtopicResponse(
                        subtopic.Id, subtopic.Name, subtopic.DocumentId, subtopic.Position, subtopic.IsHiddenUnder(topic)))]));
    }
}

internal sealed record SubtopicResponse(Guid Id, string Name, Guid? DocumentId, int Position, bool Hidden);