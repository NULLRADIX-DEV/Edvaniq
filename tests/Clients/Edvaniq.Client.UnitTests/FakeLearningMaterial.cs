using System.Diagnostics;

using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// Answers each kind of call with its queue in order and repeats the last answer after that. A paste becomes the newest
// document. Remembers what it was asked.
internal sealed class FakeLearningMaterial : ILearningMaterial
{
    private readonly Queue<CallOutcome<IReadOnlyList<DocumentInfo>>> documents = new();
    private readonly Queue<CallOutcome<IReadOnlyList<TopicInfo>>> topics = new();
    private readonly Queue<CallOutcome<DocumentInfo>> pastes = new();
    private readonly Queue<CallOutcome<DocumentInfo>> retries = new();

    public int DocumentCalls => DocumentCallTimes.Count;

    public List<long> DocumentCallTimes { get; } = [];

    public int TopicCalls { get; private set; }

    public List<(string? Title, string Text)> Pasted { get; } = [];

    // The goal of each paste and upload.
    public List<Guid?> Goals { get; } = [];

    public List<Guid> Retried { get; } = [];

    // While set, every paste waits until the test opens it.
    public TaskCompletionSource? PasteGate { get; set; }

    public TaskCompletionSource? UploadGate { get; set; }

    public FakeLearningMaterial Documents(params DocumentInfo[] list) => Documents(CallOutcome<IReadOnlyList<DocumentInfo>>.Ok(list));

    public FakeLearningMaterial Documents(CallOutcome<IReadOnlyList<DocumentInfo>> outcome)
    {
        documents.Enqueue(outcome);
        return this;
    }

    public FakeLearningMaterial Topics(params TopicInfo[] list) => Topics(CallOutcome<IReadOnlyList<TopicInfo>>.Ok(list));

    public FakeLearningMaterial Topics(CallOutcome<IReadOnlyList<TopicInfo>> outcome)
    {
        topics.Enqueue(outcome);
        return this;
    }

    public FakeLearningMaterial Paste(CallOutcome<DocumentInfo> outcome)
    {
        pastes.Enqueue(outcome);
        return this;
    }

    // While set, every list of documents waits until the test opens it.
    public TaskCompletionSource? ListGate { get; set; }

    // Calls before this one pass the gate.
    public int GatedFrom { get; set; } = 1;

    public TaskCompletionSource GateReached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<CallOutcome<IReadOnlyList<DocumentInfo>>> ListDocumentsAsync(CancellationToken cancellationToken = default)
    {
        DocumentCallTimes.Add(Stopwatch.GetTimestamp());
        var next = Next(documents, CallOutcome<IReadOnlyList<DocumentInfo>>.Ok([]));
        if (ListGate is not null && DocumentCalls >= GatedFrom)
        {
            GateReached.TrySetResult();
            await ListGate.Task.WaitAsync(cancellationToken);
        }

        return next;
    }

    // While set, every list of topics waits until the test opens it.
    public TaskCompletionSource? TopicGate { get; set; }

    public async Task<CallOutcome<IReadOnlyList<TopicInfo>>> ListTopicsAsync(CancellationToken cancellationToken = default)
    {
        TopicCalls++;
        var next = Next(topics, CallOutcome<IReadOnlyList<TopicInfo>>.Ok([]));
        if (TopicGate is not null)
        {
            await TopicGate.Task.WaitAsync(cancellationToken);
        }

        return next;
    }

    public async Task<CallOutcome<DocumentInfo>> PasteAsync(string? title, string text, Guid? learningGoalId = null, CancellationToken cancellationToken = default)
    {
        Pasted.Add((title, text));
        Goals.Add(learningGoalId);
        if (PasteGate is not null)
        {
            await PasteGate.Task;
        }

        return Next(pastes, CallOutcome<DocumentInfo>.Failed());
    }

    public List<(string FileName, byte[] Content)> Uploaded { get; } = [];

    private readonly Queue<CallOutcome<DocumentInfo>> uploads = new();

    public FakeLearningMaterial Upload(CallOutcome<DocumentInfo> outcome)
    {
        uploads.Enqueue(outcome);
        return this;
    }

    public async Task<CallOutcome<DocumentInfo>> UploadAsync(string fileName, Stream content, Guid? learningGoalId = null, CancellationToken cancellationToken = default)
    {
        using var copy = new MemoryStream();
        await content.CopyToAsync(copy, cancellationToken);
        Uploaded.Add((fileName, copy.ToArray()));
        Goals.Add(learningGoalId);
        if (UploadGate is not null)
        {
            await UploadGate.Task;
        }

        return Next(uploads, CallOutcome<DocumentInfo>.Failed());
    }

    public FakeLearningMaterial Retry(CallOutcome<DocumentInfo> outcome)
    {
        retries.Enqueue(outcome);
        return this;
    }

    public TaskCompletionSource? RetryGate { get; set; }

    public async Task<CallOutcome<DocumentInfo>> RetryAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        Retried.Add(documentId);
        if (RetryGate is not null)
        {
            await RetryGate.Task;
        }

        return Next(retries, CallOutcome<DocumentInfo>.Failed());
    }

    private readonly Queue<CallOutcome<bool>> deletions = new();

    public List<Guid> Deleted { get; } = [];

    // What each deletion said about the user's own cards.
    public List<bool?> Choices { get; } = [];

    public CallOutcome<IReadOnlyList<Guid>> RemovedTopics { get; set; } = CallOutcome<IReadOnlyList<Guid>>.Ok([]);

    public Task<CallOutcome<IReadOnlyList<Guid>>> RemovedTopicsAsync(Guid documentId, CancellationToken cancellationToken = default) =>
        Task.FromResult(RemovedTopics);

    public TaskCompletionSource? DeleteGate { get; set; }

    public FakeLearningMaterial Delete(CallOutcome<bool> outcome)
    {
        deletions.Enqueue(outcome);
        return this;
    }

    public async Task<CallOutcome<bool>> DeleteAsync(Guid documentId, bool? deleteOwnCards = null, CancellationToken cancellationToken = default)
    {
        Deleted.Add(documentId);
        Choices.Add(deleteOwnCards);
        if (DeleteGate is not null)
        {
            await DeleteGate.Task;
        }

        return Next(deletions, CallOutcome<bool>.Failed());
    }

    private static T Next<T>(Queue<T> queue, T otherwise) =>
        queue.Count > 1 ? queue.Dequeue() : queue.Count == 1 ? queue.Peek() : otherwise;
}