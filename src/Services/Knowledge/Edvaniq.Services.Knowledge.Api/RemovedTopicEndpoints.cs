using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Knowledge.Application;

namespace Edvaniq.Services.Knowledge.Api;

internal static class RemovedTopicEndpoints
{
    public static IEndpointRouteBuilder MapRemovedTopicEndpoints(this IEndpointRouteBuilder app)
    {
        // Someone else's document, an unknown one and one without topics all give an empty list.
        app.MapGet("/documents/{id:guid}/removed-topics", async (
            Guid id, IDeletedDocuments documents, ICurrentUser user, CancellationToken cancellationToken) =>
            (await documents.PreviewAsync(user.Id, id, cancellationToken))
            .Select(topic => new RemovedTopicResponse(topic.Id, topic.ParentId, topic.Name, topic.Hidden)));

        return app;
    }
}

internal sealed record RemovedTopicResponse(Guid Id, Guid? ParentId, string Name, bool Hidden);