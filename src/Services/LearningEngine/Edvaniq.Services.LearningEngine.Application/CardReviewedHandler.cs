using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Flashcards.Contracts;
using Edvaniq.Services.LearningEngine.Domain;

using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.LearningEngine.Application;

// Same as AnswerRecordedHandler, but a card also brings its rating
public sealed partial class CardReviewedHandler(ILearningRecords records, ILogger<CardReviewedHandler> logger)
    : IIntegrationEventHandler<CardReviewed>
{
    public async Task HandleAsync(CardReviewed integrationEvent, CancellationToken cancellationToken)
    {
        if (await records.ExistsAsync(integrationEvent.AnswerId, cancellationToken))
        {
            return;
        }

        if (!await records.IsTopicKnownAsync(integrationEvent.UserId, integrationEvent.TopicId, cancellationToken))
        {
            LogTopicNotKnownYet(integrationEvent.AnswerId, integrationEvent.TopicId);
        }

        records.Add(LearningRecord.Create(
            integrationEvent.AnswerId,
            integrationEvent.UserId,
            integrationEvent.TopicId,
            integrationEvent.ItemId,
            integrationEvent.SessionId,
            integrationEvent.Correct,
            integrationEvent.Difficulty,
            integrationEvent.ResponseTimeMs,
            integrationEvent.Confidence,
            (Domain.Mode)integrationEvent.Source,
            integrationEvent.AnsweredAt,
            (Domain.CardRating)integrationEvent.Rating));
    }

    // Ids only, never the user or the rating
    [LoggerMessage(Level = LogLevel.Information, Message = "Card review {AnswerId} is kept for topic {TopicId}, which isn't known yet; it counts once the topic is")]
    private partial void LogTopicNotKnownYet(Guid answerId, Guid topicId);
}