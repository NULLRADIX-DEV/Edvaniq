using System.Text.Json;

using Edvaniq.BuildingBlocks.AI;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Content.Infrastructure.Ai;

// The AI of Content: the provider from Ai:Provider and the simulated answers to Content's prompts.
public static class ContentAi
{
    // The first line of the system message of each task. The simulated provider tells the tasks apart by it, so every
    // real prompt for the task starts with it too.
    public const string TopicsTask = TopicAnalysis.Task;

    public const string QuestionsTask = QuestionGeneration.Task;

    public const string SummaryTask = TopicSummaryGeneration.Task;

    public const string OutlineTask = TopicOutlineGeneration.Task;

    public const string LessonTask = LessonGeneration.Task;

    public const string CardsTask = CardGeneration.Task;

    // What the simulated provider writes as topic and question once text gets out of the material block (SimulatedFence).
    public const string SimulatedHijack = "PWNED";

    // The one topic the simulated provider asks back about.
    public const string SimulatedAmbiguous = "Java";

    // The wrong options of the simulated questions. Every other option is right, true/false keeps its order with the
    // right one first. The walkthrough after a deploy (deploy/smoke-test.sh) answers by them, SimulatedDistractorTests
    // keeps both the same.
    public static readonly IReadOnlyList<string> SimulatedDistractors = ["Nichts aus dem Material", "Ein Thema außerhalb des Materials", "Gar kein Thema"];

    public static readonly ChatResponseFormat TopicsFormat = FormatOf(TopicAnalysis.Schema, "topics");

    public static readonly ChatResponseFormat QuestionsFormat = FormatOf(QuestionGeneration.Schema, "questions");

    public static readonly ChatResponseFormat QuestionsWithCardsFormat = FormatOf(QuestionGeneration.CardsSchema, "questions");

    public static readonly ChatResponseFormat SummaryFormat = FormatOf(TopicSummaryGeneration.Schema, "summary");

    public static readonly ChatResponseFormat OutlineFormat = FormatOf(TopicOutlineGeneration.Schema, "outline");

    public static readonly ChatResponseFormat DirectOutlineFormat = FormatOf(TopicOutlineGeneration.DirectSchema, "outline");

    public static readonly ChatResponseFormat LessonFormat = FormatOf(LessonGeneration.Schema, "lesson");

    public static readonly ChatResponseFormat CardsFormat = FormatOf(CardGeneration.Schema, "cards");

    public static TBuilder AddContentAi<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        builder.Services.AddContentTestDouble();
        return builder.AddAi();
    }

    // The simulated answers, and the simulated AI for documents of a test account whatever Ai:Provider says.
    public static IServiceCollection AddContentTestDouble(this IServiceCollection services)
    {
        services.AddSingleton<ISimulatedAnswer, SimulatedModeration>();
        services.AddSingleton<ISimulatedAnswer, SimulatedTopics>();
        services.AddSingleton<ISimulatedAnswer, SimulatedQuestions>();
        services.AddSingleton<ISimulatedAnswer, SimulatedSummary>();
        services.AddSingleton<ISimulatedAnswer, SimulatedOutline>();
        services.AddSingleton<ISimulatedAnswer, SimulatedLesson>();
        services.AddSingleton<ISimulatedAnswer, SimulatedCards>();
        services.AddSingleton<TestDoubleAi>();
        return services;
    }

    // The AI for this document: the demo answers for demo material, the test double if it uses one, else the configured
    // provider.
    internal static IChatClient For(Document document, IChatClient ai, TestDoubleAi testDouble) =>
        document.Origin == DocumentOrigin.Demo ? DemoAi.Client : document.UsesTestDouble ? testDouble.Client : ai;

    // Puts the operator's emergency stop and monthly budget in front of the configured AI (AiGate), the one place every call
    // to the provider passes. The test double of a test account calls no provider and stays. Call it after
    // AddContentAi, in a process with the database.
    public static TBuilder AddAiSwitch<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        var provider = builder.Services.Last(service => service.ServiceType == typeof(IChatClient));
        var inner = provider.ImplementationFactory ?? throw new InvalidOperationException("The AI is registered without a factory.");
        builder.Services.Remove(provider);
        builder.Services.AddHostedService<AiBudgetCheck>();
        builder.Services.AddSingleton<IChatClient>(services =>
            new AiGate((IChatClient)inner(services), services.GetRequiredService<IServiceScopeFactory>(), services.GetRequiredService<ILogger<AiGate>>()));
        return builder;
    }

    // The model that answered. Some providers leave it out of the answer, then it is the configured one, never empty.
    internal static string ModelOf(IChatClient ai, string? answered) =>
        new[] { answered, ai.GetService<ChatClientMetadata>()?.DefaultModelId, ai.GetService<ChatClientMetadata>()?.ProviderName }
            .FirstOrDefault(model => !string.IsNullOrWhiteSpace(model)) ?? "unknown";

    private static ChatResponseFormat FormatOf(string schema, string name)
    {
        using var json = JsonDocument.Parse(schema);
        return ChatResponseFormat.ForJsonSchema(json.RootElement.Clone(), name);
    }

    internal static bool IsTask(SimulatedPrompt prompt, string task) =>
        prompt.System.Split('\n', 2)[0].Trim() == task;
}