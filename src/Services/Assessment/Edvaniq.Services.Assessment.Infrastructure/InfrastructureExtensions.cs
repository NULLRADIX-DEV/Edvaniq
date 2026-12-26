using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Assessment.Application;
using Edvaniq.Services.Content.Contracts;
using Edvaniq.Services.Identity.Contracts;
using Edvaniq.Services.Knowledge.Contracts;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Edvaniq.Services.Assessment.Infrastructure;

public static class InfrastructureExtensions
{
    // The service's own database. Aspire passes it as ConnectionStrings:assessmentdb (AddServiceDatabase in AppHost.cs).
    public const string DatabaseName = "assessmentdb";

    // The name of the service in lower case. The stream of its events and the subjects below it are named after it.
    public const string ServiceKey = "assessment";

    public static TBuilder AddInfrastructure<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        builder.Services.AddMySqlDbContext<AssessmentDbContext>(DatabaseName);
        builder.Services.AddScoped<IQuestions, Questions>();
        builder.Services.AddScoped<IAttempts, Attempts>();
        builder.Services.AddScoped<Quiz>();
        builder.Services.AddScoped<IBlockQuizzes, BlockQuizzes>();
        builder.Services.AddScoped<BlockQuizOpener>();
        builder.Services.AddScoped<ReviewQuizOpener>();
        builder.Services.AddScoped<PlacementQuizOpener>();
        builder.Services.AddScoped<PlacementQuizAnswers>();
        builder.Services.AddScoped<WeaknessQuiz>();
        builder.Services.AddScoped<IQuestionPools, QuestionPools>();
        builder.Services.AddScoped<IFlaggedQuestions, FlaggedQuestions>();
        builder.Services.AddScoped<QuestionFlagging>();
        builder.Services.AddScoped<QuestionCards>();
        builder.Services.AddSingleton<ReportReminder>();
        builder.Services.AddHostedService(provider => provider.GetRequiredService<ReportReminder>());
        builder.Services.AddSingleton<ReportDecisionRetention>();
        builder.Services.AddHostedService(provider => provider.GetRequiredService<ReportDecisionRetention>());

        // Attempts and block quizzes go after AttemptRetention:Days (#962).
        builder.Services.AddOptions<AttemptRetentionOptions>()
            .BindConfiguration(AttemptRetentionOptions.Section)
            .Validate(options => options.Days >= 1 && options.BatchSize >= 1, "AttemptRetention needs Days and BatchSize of 1 or more.")
            .ValidateOnStart();
        builder.Services.AddSingleton<AttemptRetention>();
        builder.Services.AddHostedService(provider => provider.GetRequiredService<AttemptRetention>());

        // Outbox, dispatcher and consumers. They only run when a broker is configured (ConnectionStrings:nats).
        builder.Services.AddMessaging<AssessmentDbContext>(ServiceKey);
        builder.Services.AddIntegrationEventHandler<ItemsGenerated, ItemsGeneratedHandler>();
        builder.Services.AddScoped<IDeletedDocuments, DeletedDocuments>();
        builder.Services.AddIntegrationEventHandler<DocumentDeleted, DocumentDeletedHandler>();
        builder.Services.AddScoped<IKnownTopics, KnownTopics>();
        builder.Services.AddIntegrationEventHandler<TopicsChanged, TopicsChangedHandler>();

        // Every IOwnedByUser entity, questions included.
        builder.Services.AddUserDeletion<AssessmentDbContext, UserDeletedHandler>();
        builder.Services.AddIntegrationEventHandler<UserDeleted, UserDeletedHandler>();

        builder.Services.AddDeletionReplay<DocumentReplay>("document");
        builder.Services.AddDeletionReplay<TopicReplay>("topic");
        builder.Services.AddDeletionsElsewhere("learning-goal");
        builder.Services.AddUserDataExport<AssessmentDbContext, AssessmentExport>(ServiceKey);

        // Ready only with a reachable database, alive without it.
        builder.Services.AddHealthChecks()
            .AddMySqlReadinessCheck(DatabaseName);

        return builder;
    }

    // Only for the operator's command.
    public static IServiceCollection AddReports(this IServiceCollection services) => services.AddScoped<IReports, Reports>();

    // Brings the database to the latest migration and returns the exit code.
    public static int RunMigrations(this IHost host) => host.RunMigrations<AssessmentDbContext>();
}