using Edvaniq.BuildingBlocks.Web;
using Edvaniq.Services.Flashcards.Application;

namespace Edvaniq.Services.Flashcards.Api;

// What a topic's generated cards ask already, for Content's worker. No gateway route leads here.
internal static class CardFrontEndpoints
{
    public const string ContentClient = "content";

    public static IEndpointRouteBuilder MapCardFrontEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/internal/topics/{topicId:guid}/card-fronts", async (Guid topicId, ICardFronts fronts, CancellationToken cancellationToken) =>
                new CardFrontsResponse(await fronts.OfTopicAsync(topicId, cancellationToken)))
            .RequireInternalClient(ContentClient);

        return app;
    }
}

internal sealed record CardFrontsResponse(IReadOnlyList<string> Fronts);