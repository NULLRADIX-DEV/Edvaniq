using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Domain;

namespace Edvaniq.Services.Flashcards.Api;

internal static class ReviewEndpoints
{
    public const string RatingInvalid = "Wähle Nochmal, Schwer, Gut oder Leicht.";
    public const string NumberInvalid = "Die Nummer der Bewertung passt nicht zur Karte.";
    public const string ResponseTimeInvalid = "Die Antwortzeit fehlt oder ist negativ.";
    public const string Expired = "Diese Bewertung ist schon gespeichert.";

    public static IEndpointRouteBuilder MapReviewEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/cards/{id:guid}/reviews", async (Guid id, ReviewRequest request, CardReviews reviews, CancellationToken cancellationToken) =>
        {
            var errors = new Dictionary<string, string[]>();
            var rating = RatingOf(request.Rating);
            if (rating is null)
            {
                errors["rating"] = [RatingInvalid];
            }

            if (request.Number is not >= 1)
            {
                errors["number"] = [NumberInvalid];
            }

            if (request.ResponseTimeMs is not >= 0)
            {
                errors["responseTimeMs"] = [ResponseTimeInvalid];
            }

            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            var review = new CardReview(request.Number!.Value, rating!.Value, request.ResponseTimeMs!.Value, request.SessionId);
            var reviewed = await reviews.ReviewAsync(id, review, cancellationToken);
            return reviewed.Error switch
            {
                null => Results.Ok(ReviewResponse.From(reviewed.Answer!)),
                ReviewError.WrongNumber => Results.ValidationProblem(new Dictionary<string, string[]> { ["number"] = [NumberInvalid] }),
                ReviewError.Expired => Results.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    detail: Expired,
                    extensions: new Dictionary<string, object?> { ["code"] = "reviewExpired" }),
                _ => Results.NotFound(),
            };
        });

        return app;
    }

    // By name only, Enum.Parse would take numbers too.
    private static CardRating? RatingOf(string? name) => name switch
    {
        "again" => CardRating.Again,
        "hard" => CardRating.Hard,
        "good" => CardRating.Good,
        "easy" => CardRating.Easy,
        _ => null,
    };

    internal static string Name(CardRating rating) => rating.ToString().ToLowerInvariant();
}

// Number is the card's nextReviewNumber, ResponseTimeMs runs from showing the card to the rating.
internal sealed record ReviewRequest(int? Number, string? Rating, int? ResponseTimeMs, Guid? SessionId);

// Id is the answerId of the learning record.
internal sealed record ReviewResponse(Guid Id, Guid CardId, int Number, string Rating, DateOnly DueOn, int NextReviewNumber)
{
    public static ReviewResponse From(Answer answer) =>
        new(answer.Id, answer.CardId, answer.Number, ReviewEndpoints.Name(answer.Rating), answer.DueOn, answer.Number + 1);
}