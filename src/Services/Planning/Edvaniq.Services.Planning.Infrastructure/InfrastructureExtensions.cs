using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Identity.Contracts;
using Edvaniq.Services.Knowledge.Contracts;
using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Contracts;
using Edvaniq.Services.Planning.Domain;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Edvaniq.Services.Planning.Infrastructure;

public static class InfrastructureExtensions
{
    // The service's own database. Aspire passes it as ConnectionStrings:planningdb (AddServiceDatabase in AppHost.cs).
    public const string DatabaseName = "planningdb";

    // The name of the service in lower case. The stream of its events and the subjects below it are named after it.
    public const string ServiceKey = "planning";

    public static TBuilder AddInfrastructure<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        builder.Services.AddMySqlDbContext<PlanningDbContext>(DatabaseName);
        builder.Services.AddScoped<IExampleItems, ExampleItems>();
        builder.Services.AddScoped<IPings, Pings>();
        builder.Services.AddScoped<ILearningGoals, LearningGoals>();
        builder.Services.AddScoped<IGoalProfiles, GoalProfiles>();
        builder.Services.AddScoped<IDeletedLearningGoals, DeletedLearningGoals>();
        builder.Services.AddScoped<GoalChanges>();
        builder.Services.AddScoped<ILearningGoalDeletion, LearningGoalDeletion>();
        builder.Services.AddScoped<ILearningGoalCompletion, LearningGoalCompletion>();
        builder.Services.AddHostedService<DeletedLearningGoalRetention>();
        builder.Services.AddHostedService<SessionRetention>();
        builder.Services.AddHostedService<PingRetention>();
        builder.Services.TryAddSingleton(TimeProvider.System);

        builder.Services.AddOptions<DailyBudgetOptions>()
            .BindConfiguration(DailyBudgetOptions.Section)
            .Validate(
                options => options.DefaultMinutes is >= DailyBudget.MinMinutes and <= DailyBudget.MaxMinutes,
                $"{DailyBudgetOptions.Section}:DefaultMinutes must be between {DailyBudget.MinMinutes} and {DailyBudget.MaxMinutes}.")
            .ValidateOnStart();
        builder.Services.AddScoped<IDailyBudgets, DailyBudgets>();

        // Outbox, dispatcher and consumers. They only run when a broker is configured (ConnectionStrings:nats).
        builder.Services.AddMessaging<PlanningDbContext>(ServiceKey);
        builder.Services.AddIntegrationEventHandler<ExampleItemCreated, ExampleItemCreatedHandler>();
        builder.Services.AddScoped<IKnownTopics, KnownTopics>();
        builder.Services.AddScoped<IDoneBlocks, DoneBlocks>();
        builder.Services.AddScoped<IStartedBlocks, StartedBlocks>();
        builder.Services.AddScoped<ITopicPasts, TopicPasts>();
        builder.Services.AddScoped<IKeptPlans, KeptPlans>();
        builder.Services.AddScoped<TodayPlans>();
        builder.Services.AddScoped<WeekPlans>();
        builder.Services.AddScoped<ISessions, Sessions>();
        builder.Services.AddScoped<SessionReviews>();
        builder.Services.AddScoped<SessionStarts>();
        builder.Services.AddScoped<SessionChanges>();
        builder.Services.AddScoped<ReviewRenewals>();
        builder.Services.AddScoped<SessionResults>();
        builder.Services.AddScoped<IActiveTimeShares, ActiveTimeShares>();
        builder.Services.AddScoped<ActiveTimes>();
        builder.Services.AddScoped<ITopicCleanup, TopicCleanup>();
        builder.Services.AddIntegrationEventHandler<TopicsChanged, TopicsChangedHandler>();

        // Stays when the example goes.
        builder.Services.AddUserDeletion<PlanningDbContext, UserDeletedHandler>();
        builder.Services.AddIntegrationEventHandler<UserDeleted, UserDeletedHandler>();

        builder.Services.AddDeletionReplay<LearningGoalReplay>("learning-goal");
        builder.Services.AddDeletionsElsewhere("document", "topic");
        builder.Services.AddUserDataExport<PlanningDbContext, PlanningExport>(ServiceKey);

        // Ready only with a reachable database, alive without it.
        builder.Services.AddHealthChecks()
            .AddMySqlReadinessCheck(DatabaseName);

        return builder;
    }

    // Brings the database to the latest migration and returns the exit code.
    public static int RunMigrations(this IHost host) => host.RunMigrations<PlanningDbContext>();
}