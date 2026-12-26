using System.Text.Json.Nodes;

using Edvaniq.BuildingBlocks.AI;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;
using Edvaniq.Services.Content.Infrastructure.Ai;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Edvaniq.Services.Content.Infrastructure;

// The check of material and AI output before anything goes on (#298). Exchangeable: another service behind it needs
// no change in the worker. chat is the AI the document uses, a check through the AI goes the same way as its other
// calls (AiGate, cost log), one that doesn't ignores it.
public interface IModeration
{
    Task<ModerationVerdict> CheckAsync(
        Document document, IChatClient chat, IReadOnlyList<string> texts, AiReference reference, CancellationToken cancellationToken);

    // Material the operator released only stops for what no human review allows
    Task<ModerationVerdict> CheckMaterialAsync(
        Document document, IChatClient chat, IReadOnlyList<string> texts, CancellationToken cancellationToken);

    // No document to keep the answers with, each check asks anew
    Task<ModerationVerdict> CheckAsync(
        TopicOutline outline, IChatClient chat, IReadOnlyList<string> texts, CancellationToken cancellationToken);
}

// Safe, flagged with the codes that stop it, or not checked because the check failed. Not checked never passes.
public sealed record ModerationVerdict(IReadOnlyList<string> Codes, Exception? Failure, bool HumanReviewPossible = false)
{
    public static readonly ModerationVerdict Safe = new([], null);

    public bool Flagged => Codes.Count > 0;
}

// The check gave no answer it could read, twice. Not transient: the document fails like with a provider that refuses.
public sealed class ModerationUnreadableException() : Exception("The moderation gave no readable answer.");

public sealed class ModerationOptions
{
    public const string Section = "Ai:Moderation";

    // The model that classifies, on the same provider as the rest. Only configuration, required for a real provider.
    public string? Model { get; set; }

    // The routing of that model, a JSON object like Ai:OpenAiCompatible:ExtraBody, which it replaces for the check.
    public string? ExtraBody { get; set; }

    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(1);

    public int PackageCharacters { get; set; } = ModerationCheck.DefaultPackageCharacters;
}

// A flagged answer is kept too, else retrying until the AI says safe gets material through
internal sealed class AiModeration : IModeration
{
    private readonly AiAnswers answers;

    private readonly AiUsageLog usage;

    private readonly TimeProvider time;

    private readonly ModerationOptions options;

    private readonly JsonObject? extraBody;

    private readonly ILogger<AiModeration> logger;

    public AiModeration(
        AiAnswers answers, AiUsageLog usage, TimeProvider time, IOptions<ModerationOptions> options, ILogger<AiModeration> logger)
    {
        this.answers = answers;
        this.usage = usage;
        this.time = time;
        this.options = options.Value;
        this.logger = logger;
        var body = AiRequest.ParseExtraBody(this.options.ExtraBody, $"{ModerationOptions.Section}:ExtraBody");
        extraBody = body.Count == 0 ? null : body;
    }

    public Task<ModerationVerdict> CheckAsync(
        Document document, IChatClient chat, IReadOnlyList<string> texts, AiReference reference, CancellationToken cancellationToken) =>
        CheckAsync(document, chat, texts, reference, material: false, cancellationToken);

    public Task<ModerationVerdict> CheckMaterialAsync(
        Document document, IChatClient chat, IReadOnlyList<string> texts, CancellationToken cancellationToken) =>
        CheckAsync(document, chat, texts, default, material: true, cancellationToken);

    private Task<ModerationVerdict> CheckAsync(
        Document document, IChatClient chat, IReadOnlyList<string> texts, AiReference reference, bool material, CancellationToken cancellationToken) =>
        // The demo material is ours and its answers ship with it (#411), there is nothing of a user to check.
        document.Origin == DocumentOrigin.Demo
            ? Task.FromResult(ModerationVerdict.Safe)
            : CheckAsync(
                texts,
                material,
                material && document.ReleasedAt is not null,
                (messages, request) => answers.AskAsync(
                    document, AiAttempt.Moderation, ModerationCheck.PromptVersion, reference, chat, messages, ModerationCheck.Read, request,
                    cancellationToken, ModerationCheck.Stored),
                codes => ContentLog.ModerationFlagged(logger, document.Id, codes),
                attempts => ContentLog.ModerationUnreadable(logger, document.Id, attempts));

    public Task<ModerationVerdict> CheckAsync(
        TopicOutline outline, IChatClient chat, IReadOnlyList<string> texts, CancellationToken cancellationToken) =>
        CheckAsync(
            texts,
            material: false,
            released: false,
            async (messages, request) =>
            {
                var answer = await chat.AskAsync(messages, ModerationCheck.Read, request, time, cancellationToken);
                await usage.RecordOutlineAsync(
                    outline, AiAttempt.Moderation, ModerationCheck.PromptVersion, answer.Tries, request.ModelId ?? ContentAi.ModelOf(chat, null),
                    cancellationToken);
                return answer;
            },
            codes => ContentLog.ModerationFlaggedOutline(logger, outline.Id, codes),
            attempts => ContentLog.ModerationUnreadableOutline(logger, outline.Id, attempts));

    private async Task<ModerationVerdict> CheckAsync(
        IReadOnlyList<string> texts,
        bool material,
        bool released,
        Func<IReadOnlyList<ChatMessage>, StructuredRequest, Task<StructuredAnswer<IReadOnlyList<string>>>> ask,
        Action<string> logFlagged,
        Action<int> logUnreadable)
    {
        var found = new List<string>();
        var reviewable = true;
        if (!released && texts.Any(ModerationCheck.HitsLocalList))
        {
            found.Add(ModerationCheck.Local);
        }

        var request = new StructuredRequest(options.Timeout, ModelId: options.Model, ExtraBody: extraBody, Task: ModerationCheck.Task);
        foreach (var package in ModerationCheck.Packages(texts, options.PackageCharacters))
        {
            // A person may read rejected material, that takes a look at all of it
            if (found.Count > 0 && !(material && reviewable))
            {
                break;
            }

            var answer = await ask([new ChatMessage(ChatRole.User, package)], request);
            if (answer.Failure is { } failure)
            {
                return new ModerationVerdict([], failure);
            }

            if (answer.Value is not { } codes)
            {
                logUnreadable(answer.Attempts);
                return new ModerationVerdict([], new ModerationUnreadableException());
            }

            if (codes.Count > 0 && !(released && ModerationCheck.HumanReviewPossible(codes)))
            {
                found.AddRange(codes);
                reviewable &= ModerationCheck.HumanReviewPossible(codes);
            }
        }

        if (found.Count == 0)
        {
            return ModerationVerdict.Safe;
        }

        logFlagged(string.Join(',', found.Distinct()));
        return new ModerationVerdict(found, null, reviewable);
    }
}