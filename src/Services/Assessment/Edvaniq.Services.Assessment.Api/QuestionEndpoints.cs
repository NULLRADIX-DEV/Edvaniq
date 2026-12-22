using Edvaniq.Services.Assessment.Application;

namespace Edvaniq.Services.Assessment.Api;

// Flag a question as wrong or inappropriate, no reason since the event has no field for one
internal static class QuestionEndpoints
{
    public static IEndpointRouteBuilder MapQuestionEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/questions/{id:guid}/flag", async (Guid id, QuestionFlagging flagging, CancellationToken cancellationToken) =>
            await flagging.FlagAsync(id, cancellationToken) ? Results.NoContent() : Results.NotFound());

        return app;
    }
}