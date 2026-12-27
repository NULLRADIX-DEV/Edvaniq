extern alias assessment;
extern alias content;
extern alias flashcards;
extern alias knowledge;
extern alias learningengine;
extern alias planning;

using System.Net.Http.Headers;

using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Planning.Application;
using Edvaniq.Testing;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using AssessmentInfra = Edvaniq.Services.Assessment.Infrastructure;
using ContentInfra = Edvaniq.Services.Content.Infrastructure;
using FlashcardsInfra = Edvaniq.Services.Flashcards.Infrastructure;
using KnowledgeInfra = Edvaniq.Services.Knowledge.Infrastructure;
using LearningEngineInfra = Edvaniq.Services.LearningEngine.Infrastructure;
using PlanningInfra = Edvaniq.Services.Planning.Infrastructure;

namespace Edvaniq.EventFlowTests;

// The services in one process, each with its own database, connected only by NATS and real HTTP clients.
public sealed class FlowServices(MySqlTestServer mysql, NatsTestServer nats) : IAsyncLifetime
{
    private readonly List<IAsyncDisposable> hosts = [];

    private WebApplicationFactory<learningengine::Program>? learningEngine;

    public WebApplicationFactory<knowledge::Program> Knowledge { get; private set; } = null!;

    public WebApplicationFactory<content::Program> Content { get; private set; } = null!;

    public WebApplicationFactory<assessment::Program> Assessment { get; private set; } = null!;

    public WebApplicationFactory<planning::Program> Planning { get; private set; } = null!;

    public WebApplicationFactory<learningengine::Program> LearningEngine => learningEngine!;

    public WebApplicationFactory<flashcards::Program> Flashcards { get; private set; } = null!;

    public IReadOnlyList<Receiver> Receivers { get; private set; } = [];

    public TrustedKeys Keys { get; } = new();

    // Asked before every call of Planning for the due cards
    public Func<bool>? DueCardsAreDown { get; set; }

    public async ValueTask InitializeAsync()
    {
        // Asks the Planning below for deleted learning goals
        Knowledge = await StartAsync<knowledge::Program, KnowledgeInfra.KnowledgeDbContext>(
            KnowledgeInfra.InfrastructureExtensions.DatabaseName,
            services =>
            {
                services.AddHttpClient("identity").ConfigurePrimaryHttpMessageHandler(() => new IdentityStub());
                services.AddHttpClient<KnowledgeInfra.PlanningDeletedGoals>()
                    .ConfigurePrimaryHttpMessageHandler(() => new LateHandler(() => Planning.Server.CreateHandler()));
            },
            new()
            {
                ["services:identity-api:http:0"] = "http://identity-api",
                ["services:planning-api:http:0"] = "http://planning-api",
                ["InternalToken:ClientSecret"] = IdentityStub.ClientSecret,
            });
        // Planning asks the LearningEngine and the Assessment below for the mastery and the ready question pools, with
        // the token of the user whose plan it is. Those hosts start later, so the handlers are only made on the first
        // call. Without the pools a plan waited for the resilience timeouts of an address that isn't there (#378).
        var planningHost = await StartAsync<planning::Program, PlanningInfra.PlanningDbContext>(
            PlanningInfra.InfrastructureExtensions.DatabaseName,
            services =>
            {
                services.AddHttpClient<IMasterySource, PlanningInfra.LearningEngineMastery>()
                    .ConfigurePrimaryHttpMessageHandler(() => learningEngine!.Server.CreateHandler());
                services.AddHttpClient<IQuestionPoolSource, PlanningInfra.AssessmentQuestionPools>()
                    .ConfigurePrimaryHttpMessageHandler(() => Assessment.Server.CreateHandler());

                // The review of a session (#458).
                services.AddHttpClient<ICardSource, PlanningInfra.FlashcardsDueCards>()
                    .ConfigurePrimaryHttpMessageHandler(() => new OutageHandler(() => DueCardsAreDown?.Invoke() == true, Flashcards.Server.CreateHandler()));
                services.AddHttpClient<IMistakeSource, PlanningInfra.AssessmentMistakes>()
                    .ConfigurePrimaryHttpMessageHandler(() => Assessment.Server.CreateHandler());
                services.AddHttpClient<IDecayedTopicSource, PlanningInfra.LearningEngineDecayedTopics>()
                    .ConfigurePrimaryHttpMessageHandler(() => learningEngine!.Server.CreateHandler());

                // The result of a session (#403, #406, #1317) asks the same three.
                services.AddHttpClient<ISessionAnswers, PlanningInfra.AssessmentAnswers>()
                    .ConfigurePrimaryHttpMessageHandler(() => Assessment.Server.CreateHandler());
                services.AddHttpClient<ILearnedCards, PlanningInfra.FlashcardsLearnedCards>()
                    .ConfigurePrimaryHttpMessageHandler(() => Flashcards.Server.CreateHandler());
                services.AddHttpClient<IMasteryChanges, PlanningInfra.LearningEngineMasteryChanges>()
                    .ConfigurePrimaryHttpMessageHandler(() => learningEngine!.Server.CreateHandler());
            },
            new()
            {
                ["services:learningengine-api:http:0"] = "http://learningengine-api",
                ["services:assessment-api:http:0"] = "http://assessment-api",
                ["services:flashcards-api:http:0"] = "http://flashcards-api",
            });
        // Only the reports command adds AddReports, the running APIs never do
        var assessmentHost = await StartAsync<assessment::Program, AssessmentInfra.AssessmentDbContext>(
            AssessmentInfra.InfrastructureExtensions.DatabaseName,
            services => AssessmentInfra.InfrastructureExtensions.AddReports(services));
        Assessment = assessmentHost;

        // What the worker registers with its token, against the Knowledge above.
        var knowledge = Knowledge.CreateClient();
        knowledge.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.CreateForClient("content"));
        // The worker asks the same Planning for the profile of a document's goal, with its own token (#323).
        var planning = planningHost.CreateClient();
        planning.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.CreateForClient("content"));

        // Content asks the Planning above for the default goal, through its real client with the user's token.
        Content = await StartAsync<content::Program, ContentInfra.ContentDbContext>(
            ContentInfra.InfrastructureExtensions.DatabaseName,
            services =>
            {
                ContentInfra.InfrastructureExtensions.AddReports(services);
                services.AddSingleton<IKnowledgeTopics>(new ContentInfra.KnowledgeTopics(knowledge));
                services.AddSingleton<Edvaniq.Services.Content.Application.IGoalProfiles>(
                    new ContentInfra.PlanningGoalProfiles(planning, NullLogger<ContentInfra.PlanningGoalProfiles>.Instance));
                ContentInfra.Ai.ContentAi.AddContentTestDouble(services);
                services.AddHttpClient<Edvaniq.Services.Content.Application.ILearningGoals, ContentInfra.PlanningLearningGoals>()
                    .ConfigurePrimaryHttpMessageHandler(() => planningHost.Server.CreateHandler());

                services.AddHttpClient("identity").ConfigurePrimaryHttpMessageHandler(() => new IdentityStub());
                services.AddHttpClient<ContentInfra.PlanningDeletedGoals>()
                    .ConfigurePrimaryHttpMessageHandler(() => planningHost.Server.CreateHandler());

                // Flashcards starts below, so its handler is only made on the first call
                services.AddHttpClient<Edvaniq.Services.Content.Application.ICardFronts, ContentInfra.FlashcardsCardFronts>(client => client.BaseAddress = ContentInfra.FlashcardsCardFronts.Address)
                    .ConfigurePrimaryHttpMessageHandler(() => Flashcards.Server.CreateHandler())
                    .WithInternalToken();

                // The sections of a topic for its summary, from the Knowledge above with the user's token.
                services.AddHttpClient<Edvaniq.Services.Content.Application.ITopicMaterial, ContentInfra.KnowledgeTopicMaterial>()
                    .ConfigurePrimaryHttpMessageHandler(() => Knowledge.Server.CreateHandler());
            },
            new()
            {
                ["services:identity-api:http:0"] = "http://identity-api",
                ["services:planning-api:http:0"] = "http://planning-api",
                ["services:knowledge-api:http:0"] = "http://knowledge-api",
                ["services:flashcards-api:http:0"] = "http://flashcards-api",
                ["InternalToken:ClientSecret"] = IdentityStub.ClientSecret,
                ["FileStorage:Directory"] = Path.Combine(Path.GetTempPath(), "edvaniq-flow-files", Guid.NewGuid().ToString("N")),
            });
        Planning = planningHost;
        var learningEngineHost = await StartAsync<learningengine::Program, LearningEngineInfra.LearningEngineDbContext>(LearningEngineInfra.InfrastructureExtensions.DatabaseName);
        learningEngine = learningEngineHost;
        Flashcards = await StartAsync<flashcards::Program, FlashcardsInfra.FlashcardsDbContext>(
            FlashcardsInfra.InfrastructureExtensions.DatabaseName,
            services =>
            {
                FlashcardsInfra.InfrastructureExtensions.AddReports(services);
                services.AddHttpClient<Edvaniq.Services.Flashcards.Application.ITopicSource, FlashcardsInfra.KnowledgeTopicSource>()
                    .ConfigurePrimaryHttpMessageHandler(() => Knowledge.Server.CreateHandler());
                services.AddHttpClient<Edvaniq.Services.Flashcards.Application.IAnswerSource, FlashcardsInfra.AssessmentAnswerSource>()
                    .ConfigurePrimaryHttpMessageHandler(() => Assessment.Server.CreateHandler());
                services.AddHttpClient<Edvaniq.Services.Flashcards.Application.ITopicMastery, FlashcardsInfra.LearningEngineMastery>()
                    .ConfigurePrimaryHttpMessageHandler(() => learningEngine!.Server.CreateHandler());
                services.AddHttpClient<Edvaniq.Services.Flashcards.Application.IExamDates, FlashcardsInfra.PlanningExamDates>()
                    .ConfigurePrimaryHttpMessageHandler(() => Planning.Server.CreateHandler());
                services.AddHttpClient<Edvaniq.Services.Flashcards.Application.IDailyMinutes, FlashcardsInfra.PlanningDailyMinutes>()
                    .ConfigurePrimaryHttpMessageHandler(() => Planning.Server.CreateHandler());
                services.AddHttpClient<Edvaniq.Services.Flashcards.Application.ICompletedGoals, FlashcardsInfra.PlanningCompletedGoals>()
                    .ConfigurePrimaryHttpMessageHandler(() => Planning.Server.CreateHandler());
            },
            new()
            {
                ["services:knowledge-api:http:0"] = "http://knowledge-api",
                ["services:assessment-api:http:0"] = "http://assessment-api",
                ["services:learningengine-api:http:0"] = "http://learningengine-api",
                ["services:planning-api:http:0"] = "http://planning-api",
            });

        Receivers =
        [
            Receiver.For<PlanningInfra.PlanningDbContext>(
                PlanningInfra.InfrastructureExtensions.ServiceKey, planningHost.Services,
                (db, user) => db.KnownTopics.IgnoreQueryFilters().Where(topic => topic.OwnerId == user).Select(topic => topic.TopicId).ToList(),
                (db, user) => db.KnownTopics.IgnoreQueryFilters().Where(topic => topic.OwnerId == user).Select(topic => topic.LearningGoalId).Distinct().ToList(),
                (db, user) => db.TopicsSnapshots.IgnoreQueryFilters().Where(snapshot => snapshot.OwnerId == user).Max(snapshot => (DateTime?)snapshot.ChangedAt)),
            Receiver.For<AssessmentInfra.AssessmentDbContext>(
                AssessmentInfra.InfrastructureExtensions.ServiceKey, assessmentHost.Services,
                (db, user) => db.KnownTopics.IgnoreQueryFilters().Where(topic => topic.OwnerId == user).Select(topic => topic.TopicId).ToList(),
                (db, user) => db.KnownTopics.IgnoreQueryFilters().Where(topic => topic.OwnerId == user).Select(topic => topic.LearningGoalId).Distinct().ToList(),
                (db, user) => db.TopicsSnapshots.IgnoreQueryFilters().Where(snapshot => snapshot.OwnerId == user).Max(snapshot => (DateTime?)snapshot.ChangedAt)),
            Receiver.For<LearningEngineInfra.LearningEngineDbContext>(
                LearningEngineInfra.InfrastructureExtensions.ServiceKey, learningEngineHost.Services,
                (db, user) => db.KnownTopics.IgnoreQueryFilters().Where(topic => topic.OwnerId == user).Select(topic => topic.TopicId).ToList(),
                (db, user) => db.KnownTopics.IgnoreQueryFilters().Where(topic => topic.OwnerId == user).Select(topic => topic.LearningGoalId).Distinct().ToList(),
                (db, user) => db.TopicsSnapshots.IgnoreQueryFilters().Where(snapshot => snapshot.OwnerId == user).Max(snapshot => (DateTime?)snapshot.ChangedAt)),
            Receiver.For<FlashcardsInfra.FlashcardsDbContext>(
                FlashcardsInfra.InfrastructureExtensions.ServiceKey, Flashcards.Services,
                (db, user) => db.KnownTopics.IgnoreQueryFilters().Where(topic => topic.OwnerId == user).Select(topic => topic.TopicId).ToList(),
                (db, user) => db.KnownTopics.IgnoreQueryFilters().Where(topic => topic.OwnerId == user).Select(topic => topic.LearningGoalId).Distinct().ToList(),
                (db, user) => db.TopicsSnapshots.IgnoreQueryFilters().Where(snapshot => snapshot.OwnerId == user).Max(snapshot => (DateTime?)snapshot.ChangedAt)),
        ];
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var host in hosts)
        {
            await host.DisposeAsync();
        }
    }

    // The broker as Knowledge sees it, to send what another service would.
    public IMessageTransport Broker => Knowledge.Services.GetRequiredService<IMessageTransport>();

    public T QueryKnowledge<T>(Func<KnowledgeInfra.KnowledgeDbContext, T> query) => Query(Knowledge.Services, query);

    public T QueryContent<T>(Func<ContentInfra.ContentDbContext, T> query) => Query(Content.Services, query);

    public T QueryAssessment<T>(Func<AssessmentInfra.AssessmentDbContext, T> query) => Query(Assessment.Services, query);

    public T QueryPlanning<T>(Func<PlanningInfra.PlanningDbContext, T> query) => Query(Planning.Services, query);

    public T QueryLearningEngine<T>(Func<LearningEngineInfra.LearningEngineDbContext, T> query) => Query(LearningEngine.Services, query);

    public T QueryFlashcards<T>(Func<FlashcardsInfra.FlashcardsDbContext, T> query) => Query(Flashcards.Services, query);

    // The factory keeps a failed handler for good, and Knowledge asks before Planning is up
    private sealed class LateHandler(Func<HttpMessageHandler> create) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            InnerHandler ??= create();
            return base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class OutageHandler(Func<bool> isDown, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            isDown()
                ? Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable) { RequestMessage = request })
                : base.SendAsync(request, cancellationToken);
    }

    // What the operator's reports command does, per service
    public Task<T> QuestionReportsAsync<T>(Func<Edvaniq.Services.Assessment.Application.IReports, Task<T>> run) => ReportsAsync(Assessment.Services, run);

    public Task<T> CardReportsAsync<T>(Func<Edvaniq.Services.Flashcards.Application.IReports, Task<T>> run) => ReportsAsync(Flashcards.Services, run);

    public Task<T> SummaryReportsAsync<T>(Func<Edvaniq.Services.Content.Application.IReports, Task<T>> run) => ReportsAsync(Content.Services, run);

    // Both only ask Planning every 30 seconds, often long after the goal's documents and topics are gone
    public Task HeardOfDeletedGoalAsync(Guid goal) => FlowSteps.WaitForAsync(
        () => Task.FromResult(QueryContent(db => db.DeletedLearningGoals.IgnoreQueryFilters().Any(marker => marker.LearningGoalId == goal))
            && QueryKnowledge(db => db.DeletedLearningGoals.IgnoreQueryFilters().Any(marker => marker.LearningGoalId == goal))),
        "Content or Knowledge did not hear of the deleted learning goal.");

    // Waits like the tests do, but works the message out only when the time is up, so it shows the state at the end.
    public static async Task WaitForAsync(Func<Task<bool>> condition, Func<string> because, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!await condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                Assert.Fail(because());
            }

            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
    }

    // Where the questions of a document got stuck, topic by topic: its sections in Knowledge (here and in all), the pool
    // in Content, the questions and the known topic in Assessment. For the message of a wait that ran out.
    public string QuestionsOf(Guid documentId, string user)
    {
        var status = QueryContent(db => db.Documents.IgnoreQueryFilters()
            .Where(document => document.Id == documentId).Select(document => document.Status.ToString()).FirstOrDefault()) ?? "missing";
        var topics = QueryKnowledge(db => db.Topics.IgnoreQueryFilters()
            .Where(topic => topic.DocumentId == documentId).Select(topic => new { topic.Id, topic.ParentId }).ToList());
        var ids = topics.Select(topic => topic.Id).ToList();
        var sections = QueryKnowledge(db => db.TopicSections.IgnoreQueryFilters()
            .Where(section => ids.Contains(section.TopicId)).Select(section => new { section.TopicId, section.DocumentId }).ToList());
        var pools = QueryContent(db => db.QuestionPools.IgnoreQueryFilters()
            .Where(pool => ids.Contains(pool.TopicId)).Select(pool => pool.TopicId).ToList());
        var questions = QueryAssessment(db => db.Questions.IgnoreQueryFilters()
            .Where(question => question.OwnerId == user && question.TopicId != null).Select(question => question.TopicId!.Value).ToList());
        var known = QueryAssessment(db => db.KnownTopics.IgnoreQueryFilters()
            .Where(topic => topic.OwnerId == user).Select(topic => topic.TopicId).ToList());
        var lines = topics.Select(topic =>
            $"topic {topic.Id} parent {topic.ParentId?.ToString() ?? "-"}: "
            + $"sections here {sections.Count(section => section.TopicId == topic.Id && section.DocumentId == documentId)} "
            + $"of {sections.Count(section => section.TopicId == topic.Id)}, pool {pools.Contains(topic.Id)}, "
            + $"questions {questions.Count(question => question == topic.Id)}, known in Assessment {known.Contains(topic.Id)}");
        return $"Document {documentId} is {status}, {topics.Count} topics in Knowledge:{Environment.NewLine}"
            + string.Join(Environment.NewLine, lines);
    }

    private static async Task<T> ReportsAsync<TReports, T>(IServiceProvider services, Func<TReports, Task<T>> run)
        where TReports : notnull
    {
        using var scope = services.CreateScope();
        return await run(scope.ServiceProvider.GetRequiredService<TReports>());
    }

    private async Task<WebApplicationFactory<TEntryPoint>> StartAsync<TEntryPoint, TContext>(
        string database, Action<IServiceCollection>? services = null, Dictionary<string, string>? settings = null)
        where TEntryPoint : class
        where TContext : DbContext
    {
        var connectionString = await mysql.CreateDatabaseAsync(database);
        settings ??= [];
        settings[$"ConnectionStrings:{database}"] = connectionString;
        settings[$"ConnectionStrings:{MessagingExtensions.NatsConnectionName}"] = nats.Url;
        settings["WarmUp:Enabled"] = "false";
        var host = new ServiceHost<TEntryPoint>(settings, Keys, services);
        hosts.Add(host);

        // The same synchronous call the migrate step makes. Services starts the host with the new database.
        using var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<TContext>().Database.Migrate();
        return host;
    }

    internal static T Query<TContext, T>(IServiceProvider services, Func<TContext, T> query)
        where TContext : DbContext
    {
        using var scope = services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<TContext>());
    }
}

// What a test needs to know of a receiver: which topics of a user it knows and in which learning goals, which state it
// took last, and how many messages its TopicsChanged consumer has handled.
public sealed record Receiver(
    string Name,
    Func<string, IReadOnlyList<Guid>> KnownTopics,
    Func<string, IReadOnlyList<Guid>> Goals,
    Func<string, DateTime?> ChangedAt,
    Func<Guid, int> InboxEntries)
{
    public static Receiver For<TContext>(
        string service,
        IServiceProvider services,
        Func<TContext, string, List<Guid>> knownTopics,
        Func<TContext, string, List<Guid>> goals,
        Func<TContext, string, DateTime?> changedAt)
        where TContext : DbContext
    {
        var consumer = $"{service}-TopicsChangedHandler";
        return new(
            service,
            user => FlowServices.Query<TContext, List<Guid>>(services, db => knownTopics(db, user)),
            user => FlowServices.Query<TContext, List<Guid>>(services, db => goals(db, user)),
            user => FlowServices.Query<TContext, DateTime?>(services, db => changedAt(db, user)),
            messageId => FlowServices.Query<TContext, int>(
                services, db => db.Set<InboxMessage>().Count(entry => entry.MessageId == messageId && entry.Consumer == consumer)));
    }

    public override string ToString() => Name;
}