using Edvaniq.BuildingBlocks.AI;
using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.BuildingBlocks.Infrastructure.Export;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Infrastructure.Ai;
using Edvaniq.Services.Content.Infrastructure.Files;
using Edvaniq.Services.Identity.Contracts;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Edvaniq.Services.Content.Infrastructure;

public static class InfrastructureExtensions
{
    // The service's own database. Aspire passes it as ConnectionStrings:contentdb (AddServiceDatabase in AppHost.cs).
    public const string DatabaseName = "contentdb";

    // The name of the service in lower case. The stream of its events and the subjects below it are named after it.
    public const string ServiceKey = "content";

    public static TBuilder AddInfrastructure<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        builder.Services.AddMySqlDbContext<ContentDbContext>(DatabaseName);
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddScoped<IDocuments, Documents>();
        builder.Services.AddScoped<DocumentDeletion>();
        builder.Services.AddScoped<IDeletedLearningGoals, DeletedLearningGoals>();
        builder.Services.AddHostedService<DeletedLearningGoalSweep>();
        builder.Services.AddInternalToken(ServiceKey);
        builder.Services.AddHttpClient<PlanningDeletedGoals>(client => client.BaseAddress = PlanningDeletedGoals.Address)
            .WithInternalToken();
        builder.Services.AddHostedService<DeletedLearningGoalPoll>();
        builder.Services.AddScoped<IDemo, Demo>();
        builder.Services.AddScoped<ITopicSummaries, TopicSummaries>();
        builder.Services.AddScoped<ICardRequests, CardRequests>();
        builder.Services.AddSingleton<ReportReminder>();
        builder.Services.AddHostedService(provider => provider.GetRequiredService<ReportReminder>());
        builder.Services.AddSingleton<ReportDecisionRetention>();
        builder.Services.AddHostedService(provider => provider.GetRequiredService<ReportDecisionRetention>());
        builder.Services.AddScoped<ITopicOutlines, TopicOutlines>();
        builder.Services.AddFileStore();
        builder.Services.AddScoped<StoredFiles>();
        builder.Services.AddScoped<IFiles>(services => services.GetRequiredService<StoredFiles>());
        builder.Services.AddScoped<IUserFiles>(services => services.GetRequiredService<StoredFiles>());
        builder.Services.AddHostedService<FileSweeper>();
        builder.Services.AddScoped<AiUsageReport>();
        builder.Services.AddSingleton<AiUsageLog>();
        builder.Services.AddSingleton<AiAnswers>();
        builder.Services.AddScoped<IAiSwitch, AiSwitches>();
        builder.Services.AddScoped<IAiBudget, AiBudgets>();
        builder.Services.AddScoped<IAiProviderStatus, AiProviderStatus>();
        builder.Services.AddModeration(builder.Configuration, required: false);
        builder.Services.AddPageQuota();

        // Outbox, dispatcher and consumers. They only run when a broker is configured (ConnectionStrings:nats).
        builder.Services.AddMessaging<ContentDbContext>(ServiceKey);

        builder.Services.AddUserDeletion<ContentDbContext, UserDeletedHandler>();
        builder.Services.AddScoped<IAiUsageArchive, AiUsageArchive>();
        builder.Services.AddIntegrationEventHandler<UserDeleted, UserDeletedHandler>();

        builder.Services.AddDeletionReplay<LearningGoalReplay>("learning-goal");
        builder.Services.AddDeletionReplay<DocumentReplay>("document");
        builder.Services.AddDeletionsElsewhere("topic");
        builder.Services.AddUserDataExport<ContentDbContext, ContentExport>(ServiceKey);
        builder.Services.AddScoped<IUserExportFiles, UserExportFiles>();

        // Ready only with a reachable database, alive without it.
        builder.Services.AddHealthChecks()
            .AddMySqlReadinessCheck(DatabaseName);

        return builder;
    }

    // The worker: the same database, without a user, and the jobs that run in the background. It sends events through
    // the outbox but handles none, the API consumes them. A second consumer here would handle every event twice. Both
    // dispatchers send from the same outbox, each takes other rows. QuestionPools needs an IKnowledgeTopics, the worker
    // registers it with its own token.
    public static TBuilder AddWorkerInfrastructure<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        builder.Services.AddMySqlDbContext<ContentDbContext>(DatabaseName);
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<ICurrentUser, NoUser>();
        builder.Services.AddFileStore();
        builder.Services.AddMessaging<ContentDbContext>(ServiceKey);
        builder.Services.AddSingleton<AiUsageLog>();
        builder.Services.AddSingleton<AiAnswers>();
        builder.Services.AddScoped<IAiSwitch, AiSwitches>();
        builder.Services.AddScoped<IAiBudget, AiBudgets>();
        builder.Services.AddModeration(builder.Configuration, required: true);
        builder.Services.AddOptions<FileReadingOptions>().BindConfiguration(FileReadingOptions.Section);
        builder.Services.AddSingleton<FileReader>();
        builder.Services.AddPageQuota();
        builder.Services.AddHostedService<FileTextExtractor>();
        builder.Services.AddHostedService<DocumentSplitter>();
        builder.Services.AddHostedService<DocumentAnalyzer>();
        builder.Services.AddHostedService<QuestionPools>();
        builder.Services.AddHostedService<QuestionTopUps>();
        builder.Services.AddHostedService<SummaryWriter>();
        builder.Services.AddHostedService<CardWriter>();
        builder.Services.AddHostedService<OutlineWriter>();
        builder.Services.AddHostedService<LessonWriter>();
        AnalysisOptions.AddTo(builder.Services);
        builder.Services.AddHostedService<StuckAnalysisSweep>();
        builder.Services.AddSingleton<AiUsageRollup>();
        builder.Services.AddHostedService(services => services.GetRequiredService<AiUsageRollup>());
        builder.Services.AddHostedService<AiProviderWatch>();

        return builder;
    }

    // The check of material and output (#298). The worker needs a model for it with a real provider and stops without
    // one; the API only has it for tests that run the worker's jobs in its process.
    private static void AddModeration(this IServiceCollection services, IConfiguration configuration, bool required)
    {
        var options = services.AddOptions<ModerationOptions>().BindConfiguration(ModerationOptions.Section);
        if (required)
        {
            options
                .Validate(
                    moderation => configuration["Ai:Provider"] == SimulatedChatClient.Provider || !string.IsNullOrWhiteSpace(moderation.Model),
                    $"{ModerationOptions.Section}:Model is missing.")
                .ValidateOnStart();
        }

        services.AddSingleton<IModeration, AiModeration>();
    }

    // The daily page quota, the same for the Api and the worker. A limit of 0 or less stops the start.
    private static void AddPageQuota(this IServiceCollection services)
    {
        services.AddOptions<PageQuotaOptions>()
            .BindConfiguration(PageQuotaOptions.Section)
            .Validate(options => options.PagesPerDay > 0, "Content:PagesPerDay must be above 0.")
            .ValidateOnStart();
        services.AddScoped<IPageQuota, PageQuotas>();
        services.AddOptions<GenerationQuotaOptions>()
            .BindConfiguration(PageQuotaOptions.Section)
            .Validate(options => options.GenerationsPerDay > 0, "Content:GenerationsPerDay must be above 0.")
            .Validate(options => options.LessonGenerationsPerDay > 0, "Content:LessonGenerationsPerDay must be above 0.")
            .ValidateOnStart();
        services.AddScoped<IGenerationQuota, GenerationQuotas>();
    }

    // Only for the operator's document delete command, never in the running API.
    public static IServiceCollection AddDocumentOwners(this IServiceCollection services) =>
        services.AddScoped<IDocumentOwners, DocumentOwners>();

    // Only for the operator's command.
    public static IServiceCollection AddRejectedDocuments(this IServiceCollection services) =>
        services.AddScoped<IRejectedDocuments, RejectedDocuments>();

    // Only for the operator's command.
    public static IServiceCollection AddReports(this IServiceCollection services) => services.AddScoped<IReports, Reports>();

    // Without a directory neither process starts. The API writes to it, the worker only reads (FileStorage:Directory).
    private static void AddFileStore(this IServiceCollection services)
    {
        services.AddOptions<FileStorageOptions>()
            .BindConfiguration(FileStorageOptions.Section)
            .Validate(options => options.Directory.Length > 0, "FileStorage:Directory is missing.")
            .ValidateOnStart();
        services.AddSingleton<FileStore>();
    }

    // Brings the database to the latest migration and returns the exit code.
    public static int RunMigrations(this IHost host) => host.RunMigrations<ContentDbContext>();
}