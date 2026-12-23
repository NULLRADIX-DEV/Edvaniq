using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Domain;

using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Flashcards.Infrastructure;

// The Api adds the caller's token. Asking twice does no harm.
public sealed partial class AssessmentAnswerSource(HttpClient http, ILogger<AssessmentAnswerSource> logger) : IAnswerSource
{
    public static readonly Uri Address = new("https+http://assessment-api");

    // Retries included.
    public static readonly TimeSpan TotalTimeout = TimeSpan.FromSeconds(2);

    public async Task<WrongAnswer> FindAsync(Guid answerId, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.PostAsync(new Uri($"attempts/{answerId}/card", UriKind.Relative), null, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new(null, AnswerRefusal.NotFound);
            }

            if (response.StatusCode == HttpStatusCode.Conflict)
            {
                var problem = await response.Content.ReadFromJsonAsync<Problem>(JsonSerializerOptions.Web, cancellationToken);
                return new(null, problem?.Code switch
                {
                    "notWrong" => AnswerRefusal.NotWrong,
                    "flagged" => AnswerRefusal.Flagged,
                    _ => throw new InvalidDataException("Assessment refused for an unknown reason."),
                });
            }

            response.EnsureSuccessStatusCode();
            var content = await response.Content.ReadFromJsonAsync<Content>(JsonSerializerOptions.Web, cancellationToken)
                ?? throw new InvalidDataException("Assessment answered without a question.");
            return new(new AnsweredQuestion(
                content.QuestionId,
                content.TopicId,
                content.Text,
                content.Answers,
                content.Explanation,
                new CardSource(content.Source.DocumentId, content.Source.SectionId, content.Source.Model, content.Source.PromptVersion)));
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // The type only, a message could name the address.
            LogUnavailable(exception.GetType().Name);
            throw new AnswerSourceUnavailableException(exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Assessment could not be asked for an answer ({Error})")]
    private partial void LogUnavailable(string error);

    private sealed record Problem(string? Code);

    // Required, half a question must not become a card.
    private sealed record Content
    {
        public required Guid QuestionId { get; init; }

        public required Guid TopicId { get; init; }

        public required string Text { get; init; }

        public required IReadOnlyList<string> Answers { get; init; }

        public required string Explanation { get; init; }

        public required Source Source { get; init; }
    }

    private sealed record Source
    {
        public required Guid DocumentId { get; init; }

        public required Guid SectionId { get; init; }

        public required string Model { get; init; }

        public required string PromptVersion { get; init; }
    }
}