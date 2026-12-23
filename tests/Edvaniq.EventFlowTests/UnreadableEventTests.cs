using System.Text.Json;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Content.Contracts;
using Edvaniq.Services.Flashcards.Contracts;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;

using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;
using NATS.Net;

using QuestionFlagged = Edvaniq.Services.Assessment.Contracts.ItemFlagged;

namespace Edvaniq.EventFlowTests;

// A message nobody can read must not hold up the ones behind it.
[Collection(FlowCollection.Name)]
public sealed class UnreadableEventTests(FlowServices services, NatsTestServer nats)
{
    private readonly string _alice = $"alice-{Guid.NewGuid():N}";
    private readonly Guid _id = Guid.NewGuid();

    [Theory(Timeout = 120_000)]
    [InlineData("learningengine-CardReviewedHandler")]
    [InlineData("learningengine-CardFlaggedHandler")]
    [InlineData("learningengine-QuestionFlaggedHandler")]
    [InlineData("knowledge-DocumentDeletedHandler")]
    [InlineData("assessment-DocumentDeletedHandler")]
    [InlineData("flashcards-DocumentDeletedHandler")]
    public async Task UnreadableEvent_IsNotLost_AndTheNextOneStillWorks(string consumer)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var next = NextFor(consumer);
        var route = EventRoute.For(next.GetType());
        await services.Broker.EnsureStreamAsync(new StreamSpec(route.Stream, EventRoute.SubjectsOf(route.Service)), cancellationToken);
        await using var client = new NatsClient(nats.Url);
        var jetStream = client.CreateJetStreamContext();

        var (unreadable, readable) = (Guid.NewGuid(), Guid.NewGuid());
        var sent = await jetStream.PublishAsync(
            route.Subject, "{", opts: new NatsJSPubOpts { MsgId = unreadable.ToString() }, cancellationToken: cancellationToken);
        sent.EnsureSuccess();
        try
        {
            await services.Broker.PublishAsync(
                new OutgoingMessage(route.Subject, readable, JsonSerializer.Serialize(next, next.GetType(), JsonSerializerOptions.Web)),
                cancellationToken);

            await FlowSteps.WaitForAsync(() => Task.FromResult(Handled(consumer, readable)), $"{consumer} did not get past the unreadable event.");
            Assert.Equal(1, Effects(consumer));
            Assert.False(Handled(consumer, unreadable));

            // Everything up to the floor is confirmed.
            var state = await jetStream.GetConsumerAsync(route.Stream, consumer, cancellationToken);
            Assert.True(state.Info.AckFloor.StreamSeq < sent.Seq, $"{consumer} confirmed the unreadable event.");
        }
        finally
        {
            // The hosts are shared, it would come back in every later test.
            await jetStream.DeleteMessageAsync(route.Stream, new StreamMsgDeleteRequest { Seq = sent.Seq }, CancellationToken.None);
        }
    }

    private object NextFor(string consumer) => consumer.Split('-')[1] switch
    {
        "CardReviewedHandler" => new CardReviewed(
            CardReviewed.CurrentVersion, _alice, Guid.NewGuid(), _id, null, Guid.NewGuid(), true, null, 3000, null,
            Mode.Practice, DateTime.UtcNow, CardRating.Good),
        "CardFlaggedHandler" => new ItemFlagged(_alice, _id, Guid.NewGuid(), DateTime.UtcNow),
        "QuestionFlaggedHandler" => new QuestionFlagged(_alice, _id, Guid.NewGuid(), DateTime.UtcNow),
        _ => new DocumentDeleted(_alice, _id),
    };

    private int Effects(string consumer) => consumer switch
    {
        "learningengine-CardReviewedHandler" => services.QueryLearningEngine(db => db.LearningRecords.IgnoreQueryFilters().Count(record => record.ItemId == _id)),
        "knowledge-DocumentDeletedHandler" => services.QueryKnowledge(db => db.DeletedDocuments.IgnoreQueryFilters().Count(entry => entry.DocumentId == _id)),
        "assessment-DocumentDeletedHandler" => services.QueryAssessment(db => db.DeletedDocuments.IgnoreQueryFilters().Count(entry => entry.DocumentId == _id)),
        "flashcards-DocumentDeletedHandler" => services.QueryFlashcards(db => db.DeletedDocuments.IgnoreQueryFilters().Count(entry => entry.DocumentId == _id)),
        _ => services.QueryLearningEngine(db => db.FlaggedItems.IgnoreQueryFilters().Count(item => item.ItemId == _id)),
    };

    private bool Handled(string consumer, Guid messageId)
    {
        bool InInbox(DbContext db) => db.Set<InboxMessage>().Any(entry => entry.MessageId == messageId && entry.Consumer == consumer);
        return consumer.Split('-')[0] switch
        {
            "knowledge" => services.QueryKnowledge(InInbox),
            "assessment" => services.QueryAssessment(InInbox),
            "flashcards" => services.QueryFlashcards(InInbox),
            _ => services.QueryLearningEngine(InInbox),
        };
    }
}