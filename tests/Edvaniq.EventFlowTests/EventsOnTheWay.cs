using Edvaniq.BuildingBlocks.Messaging;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Edvaniq.EventFlowTests;

internal static class EventsOnTheWay
{
    // Rows that stay the same prove nothing, the broker waits 5 s before it repeats a message.
    public static Task HandledAsync(FlowServices services, params string[] users) => FlowServices.WaitForAsync(
        () => Task.FromResult(Of(services, users).Count == 0),
        () => $"Events of the users are still on their way:{Environment.NewLine}{string.Join(Environment.NewLine, Of(services, users))}",
        FlowSteps.Timeout);

    // The inboxes come first. A handler stores its own events with its entry, the outboxes then show them.
    private static List<string> Of(FlowServices services, string[] users)
    {
        var consumers = Consumers(services);
        var handled = OwnedData.InEach(services, db => db.Set<InboxMessage>().Select(entry => new { entry.MessageId, entry.Consumer }).ToList())
            .Values.SelectMany(entries => entries).Select(entry => (entry.MessageId, entry.Consumer)).ToHashSet();
        var sent = users.SelectMany(user => OwnedData.InEach(services, db => db.Set<OutboxMessage>()
            .Where(message => message.Payload.Contains(user))
            .Select(message => new { message.MessageId, message.Subject, message.SentAt }).ToList()).Values.SelectMany(messages => messages)).ToList();
        return
        [
            .. sent.Where(message => message.SentAt is null).Select(message => $"{message.Subject} {message.MessageId} is not sent"),
            .. sent.SelectMany(message => consumers[message.Subject]
                .Where(consumer => !handled.Contains((message.MessageId, consumer)))
                .Select(consumer => $"{message.Subject} {message.MessageId} is not handled by {consumer}")),
        ];
    }

    private static ILookup<string, string> Consumers(FlowServices services) =>
        new[]
        {
            services.Planning.Services, services.Content.Services, services.Knowledge.Services,
            services.Assessment.Services, services.LearningEngine.Services, services.Flashcards.Services,
        }
        .SelectMany(service => service.GetServices<EventSubscription>().Select(subscription =>
            (subscription.Route.Subject, Name: service.GetServices<IHostedService>().OfType<ConsumerHost>().Single().ConsumerName(subscription))))
        .ToLookup(consumer => consumer.Subject, consumer => consumer.Name);
}