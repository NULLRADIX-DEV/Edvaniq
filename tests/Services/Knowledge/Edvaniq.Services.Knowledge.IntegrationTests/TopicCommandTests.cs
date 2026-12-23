using System.Net.Http.Headers;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Contracts;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Knowledge.Api;
using Edvaniq.Services.Knowledge.Application;
using Edvaniq.Services.Knowledge.Contracts;
using Edvaniq.Services.Knowledge.Domain;
using Edvaniq.Services.Knowledge.Infrastructure;
using Edvaniq.Testing;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Knowledge.IntegrationTests;

// #498: a service that started to listen later gets the topics there are, the others see no difference.
public sealed class TopicCommandTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // Hiding sends the state as it always does, the command has to send the very same one.
    [Fact]
    public async Task Announce_SendsTheSameStateAsTheLastChange_ForEveryUser()
    {
        var (alice, bob) = (NewUser("alice"), NewUser("bob"));
        var topics = await AddGoalAsync(alice);
        var ofBob = await service.AddTopicAsync(bob, "Genetik");
        await HideAsync(alice, topics.Hidden);
        var version = SetOf(alice).Version;

        var (exitCode, output, error) = await RunAsync(null, "topics", "announce");

        Assert.Equal((TopicCommand.Ok, ""), (exitCode, error));
        Assert.Matches("^learning goals announced: [0-9]+, left out: [0-9]+$", output.Trim());
        var events = Events(alice);
        Assert.Equal(2, events.Count);
        Assert.Equal(StateOf(events[0]), StateOf(events[1]));
        Assert.Equal((2, 1, 1, 3), (events[1].TopicIds.Count, events[1].HiddenTopicIds.Count, events[1].Parents!.Count, events[1].Topics!.Count));
        Assert.True(events[1].ChangedAt > events[0].ChangedAt);
        Assert.Equal(version + 1, SetOf(alice).Version);
        Assert.Equal([ofBob.Id], Assert.Single(Events(bob)).TopicIds);
    }

    // The change that got through first is in the state, so nobody goes back to the one before.
    [Fact]
    public async Task ChangeMeanwhile_IsInTheAnnouncedState()
    {
        var alice = NewUser("alice");
        var topics = await AddGoalAsync(alice);

        var (exitCode, _, _) = await RunAsync(() => HideAsync(alice, topics.Hidden), "topics", "announce");

        Assert.Equal(TopicCommand.Ok, exitCode);
        var events = Events(alice);
        Assert.Equal(2, events.Count);
        Assert.All(events, changed => Assert.Equal([topics.Hidden], changed.HiddenTopicIds));
    }

    [Fact]
    public async Task DeletedUser_IsLeftOut()
    {
        var alice = NewUser("alice");
        await AddGoalAsync(alice);
        using (var scope = service.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
            db.Set<DeletedUser>().Add(DeletedUser.Of(alice, Seed.Now));
            await db.SaveChangesAsync(Cancel);
        }

        var (exitCode, output, _) = await RunAsync(null, "topics", "announce");

        Assert.Equal(TopicCommand.Ok, exitCode);
        Assert.EndsWith("left out: 1", output.Trim(), StringComparison.Ordinal);
        Assert.Empty(Events(alice));
    }

    [Theory]
    [InlineData("topics")]
    [InlineData("topics", "list")]
    [InlineData("topics", "announce", "all")]
    public async Task OtherArguments_PrintTheUsage(params string[] args)
    {
        var (exitCode, output, error) = await RunAsync(null, args);

        Assert.Equal((TopicCommand.Invalid, "", "Usage: topics announce"), (exitCode, output, error.Trim()));
    }

    // The running API can't read across users.
    [Fact]
    public void Api_HasNoTopicAnnouncement()
    {
        using var scope = service.Services.CreateScope();

        Assert.Null(scope.ServiceProvider.GetService<ITopicAnnouncement>());
    }

    private static string NewUser(string name) => $"{name}-{Guid.NewGuid():N}";

    // A topic with a subtopic and two sections, and one to hide.
    private async Task<(Guid Parent, Guid Hidden)> AddGoalAsync(string user)
    {
        var parent = Topic.Create(user, Guid.NewGuid(), "Zelle", Seed.Now);
        var hidden = Topic.Create(user, parent.LearningGoalId, "Gewebe", Seed.Now, position: 1);
        await service.AddAsync(parent, parent.AddSubtopic("Kern", Seed.Now), hidden);
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
        db.TopicSections.AddRange(parent.AssignSection(Guid.NewGuid(), Guid.NewGuid()), parent.AssignSection(Guid.NewGuid(), Guid.NewGuid()));
        await db.SaveChangesAsync(Cancel);
        return (parent.Id, hidden.Id);
    }

    private async Task HideAsync(string user, Guid topic)
    {
        using var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        using var response = await client.PutAsync($"/topics/{topic}/hidden", null, Cancel);
        Assert.True(response.IsSuccessStatusCode);
    }

    private async Task<(int ExitCode, string Output, string Error)> RunAsync(Func<Task>? meanwhile, params string[] args)
    {
        await using var host = service.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            TopicCommand.Register(services);
            if (meanwhile is not null)
            {
                var real = services.Single(entry => entry.ServiceType == typeof(IEventOutbox)).ImplementationFactory!;
                services.AddScoped<IEventOutbox>(provider => new SlowOutbox((IEventOutbox)real(provider), meanwhile));
            }
        }));
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = await TopicCommand.RunAsync(host.Services, args, output, error);
        return (exitCode, output.ToString(), error.ToString());
    }

    // Everything but the time, the order of the lists means nothing.
    private static string StateOf(TopicsChanged changed) => JsonSerializer.Serialize(changed with
    {
        ChangedAt = default,
        TopicIds = [.. changed.TopicIds.Order()],
        HiddenTopicIds = [.. changed.HiddenTopicIds.Order()],
        Parents = [.. changed.Parents!.OrderBy(link => link.TopicId)],
        Topics = [.. changed.Topics!.OrderBy(facts => facts.TopicId)],
    });

    private List<TopicsChanged> Events(string user)
    {
        var subject = EventRoute.For(typeof(TopicsChanged)).Subject;
        return [.. Query(db => db.Set<OutboxMessage>().AsNoTracking()
                .Where(message => message.Subject == subject).OrderBy(message => message.Id).Select(message => message.Payload).ToList())
            .Select(payload => JsonSerializer.Deserialize<TopicsChanged>(payload, EventJson.Options)!)
            .Where(changed => changed.UserId == user)];
    }

    private TopicSet SetOf(string user) => Query(db => db.TopicSets.IgnoreQueryFilters().AsNoTracking().Single(set => set.OwnerId == user));

    private T Query<T>(Func<KnowledgeDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>());
    }

    // Lets something else finish between the look and the save, once.
    private sealed class SlowOutbox(IEventOutbox inner, Func<Task> meanwhile) : IEventOutbox
    {
        private bool _waited;

        public void Add(IIntegrationEvent integrationEvent)
        {
            if (!_waited)
            {
                _waited = true;
                Task.Run(meanwhile).GetAwaiter().GetResult();
            }

            inner.Add(integrationEvent);
        }
    }
}