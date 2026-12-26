using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Content.Contracts;
using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Identity.Contracts;
using Edvaniq.Services.Knowledge.Contracts;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Edvaniq.Services.Flashcards.Infrastructure;

public static class InfrastructureExtensions
{
    // The service's own database. Aspire passes it as ConnectionStrings:flashcardsdb (AddServiceDatabase in AppHost.cs).
    public const string DatabaseName = "flashcardsdb";

    // The name of the service in lower case. The stream of its events and the subjects below it are named after it.
    public const string ServiceKey = "flashcards";

    public static TBuilder AddInfrastructure<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        builder.Services.AddMySqlDbContext<FlashcardsDbContext>(DatabaseName);
        builder.Services.AddScoped<ICards, Cards>();
        builder.Services.AddScoped<ICardList, CardList>();
        builder.Services.AddScoped<ICardFronts, CardFronts>();
        builder.Services.AddScoped<IFlaggedCards, FlaggedCards>();
        builder.Services.AddScoped<CardFlagging>();
        builder.Services.AddSingleton<ReportReminder>();
        builder.Services.AddHostedService(provider => provider.GetRequiredService<ReportReminder>());
        builder.Services.AddSingleton<ReportDecisionRetention>();
        builder.Services.AddHostedService(provider => provider.GetRequiredService<ReportDecisionRetention>());
        builder.Services.AddScoped<IKnownTopics, KnownTopics>();
        builder.Services.AddScoped<IDeletedTopics, DeletedTopics>();
        builder.Services.AddSingleton<DeletedTopicRetention>();
        builder.Services.AddHostedService(provider => provider.GetRequiredService<DeletedTopicRetention>());
        builder.Services.AddScoped<IAnswers, Answers>();
        builder.Services.AddScoped<CardReviews>();
        builder.Services.AddScoped<CardsForToday>();

        builder.Services.AddOptions<AnswerRetentionOptions>()
            .BindConfiguration(AnswerRetentionOptions.Section)
            .Validate(options => options.Days >= 1 && options.BatchSize >= 1, "AnswerRetention needs Days and BatchSize of 1 or more.")
            .ValidateOnStart();
        builder.Services.AddSingleton<AnswerRetention>();
        builder.Services.AddHostedService(provider => provider.GetRequiredService<AnswerRetention>());

        // Outbox, dispatcher and consumers. They only run when a broker is configured (ConnectionStrings:nats).
        builder.Services.AddMessaging<FlashcardsDbContext>(ServiceKey);
        builder.Services.AddUserDeletion<FlashcardsDbContext, UserDeletedHandler>();
        builder.Services.AddIntegrationEventHandler<UserDeleted, UserDeletedHandler>();
        builder.Services.AddIntegrationEventHandler<TopicsChanged, TopicsChangedHandler>();
        builder.Services.AddScoped<IGeneratedCards, GeneratedCards>();
        builder.Services.AddIntegrationEventHandler<ItemsGenerated, ItemsGeneratedHandler>();
        builder.Services.AddIntegrationEventHandler<DocumentDeleted, DocumentDeletedHandler>();

        builder.Services.AddDeletionReplay<DocumentReplay>("document");
        builder.Services.AddDeletionReplay<TopicReplay>("topic");
        builder.Services.AddDeletionsElsewhere("learning-goal");
        builder.Services.AddUserDataExport<FlashcardsDbContext, FlashcardsExport>(ServiceKey);

        // Ready only with a reachable database, alive without it.
        builder.Services.AddHealthChecks()
            .AddMySqlReadinessCheck(DatabaseName);

        return builder;
    }

    // Only for the operator's command.
    public static IServiceCollection AddReports(this IServiceCollection services) => services.AddScoped<IReports, Reports>();

    // Brings the database to the latest migration and returns the exit code.
    public static int RunMigrations(this IHost host) => host.RunMigrations<FlashcardsDbContext>();
}