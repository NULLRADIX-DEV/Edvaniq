using Edvaniq.Services.Assessment.Application;

namespace Edvaniq.Services.Assessment.Api;

// Flag a question as wrong or inappropriate, the reason stays in this service
internal static class QuestionEndpoints
{
    public static IEndpointRouteBuilder MapQuestionEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/questions/{id:guid}/flag", async (Guid id, FlagRequest? request, QuestionFlagging flagging, CancellationToken cancellationToken) =>
        {
            if (!FlagRequest.TryGetReason(request, out var reason))
            {
                return FlagRequest.Invalid();
            }

            return await flagging.FlagAsync(id, reason, cancellationToken) ? Results.NoContent() : Results.NotFound();
        });

        return app;
    }
}