using Edvaniq.BuildingBlocks.AI;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Infrastructure;
using Edvaniq.Services.Content.Infrastructure.Ai;
using Edvaniq.Services.Content.Infrastructure.Files;

// The reading process of one file (FileReader), before anything else: no host, no database, no broker, no secret.
if (args is [FileReadCommand.Name, var path, var format])
{
    using var output = Console.OpenStandardOutput();
    return FileReadCommand.Run(path, format, output);
}

var builder = Host.CreateApplicationBuilder(args);

builder.AddServiceDefaults();
builder.AddWorkerInfrastructure();
builder.AddContentAi();
builder.AddAiSwitch();

// Knowledge says which ids the topics of an analysis got, asked with the worker's own token.
builder.Services.AddInternalToken("content");
builder.Services.AddHttpClient<IKnowledgeTopics, KnowledgeTopics>(client => client.BaseAddress = KnowledgeTopics.Address)
    .WithInternalToken();

// Planning says level and output language of a document's goal before every AI step, asked with the same token.
builder.Services.AddHttpClient<IGoalProfiles, PlanningGoalProfiles>(client => client.BaseAddress = PlanningGoalProfiles.Address)
    .WithInternalToken();

// Flashcards says which cards a topic has before it gets more, asked with the same token.
builder.Services.AddHttpClient<ICardFronts, FlashcardsCardFronts>(client => client.BaseAddress = FlashcardsCardFronts.Address)
    .WithInternalToken();

var host = builder.Build();

// Asks the configured AI once and stops (dotnet <worker>.dll ai-check), e.g. after a deploy. Analyses nothing.
if (args is [AiCheck.Command])
{
    return await AiCheck.RunAsync(host.Services, Console.Out);
}

host.Run();
return 0;