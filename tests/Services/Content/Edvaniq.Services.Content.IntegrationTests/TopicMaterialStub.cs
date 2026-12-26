using System.Collections.Concurrent;

using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Content.Application;

namespace Edvaniq.Services.Content.IntegrationTests;

// Answers the Api's question for the sections of a topic in place of Knowledge (#344). Like Knowledge it answers only
// the owner of the topic, anyone else gets nothing as for a topic that doesn't exist.
public sealed class TopicMaterialStub
{
    private readonly ConcurrentDictionary<Guid, (string Owner, IReadOnlyList<(Guid DocumentId, Guid SectionId)> Sections)> topics = new();
    private readonly ConcurrentDictionary<Guid, bool> down = new();
    private readonly ConcurrentDictionary<Guid, bool> roofs = new();

    public ConcurrentQueue<Guid> Asked { get; } = new();

    public void Give(string owner, Guid topicId, IReadOnlyList<(Guid DocumentId, Guid SectionId)> sections) => topics[topicId] = (owner, sections);

    // A topic that only holds subtopics, the sections are theirs
    public void GiveSubtopics(string owner, Guid topicId, IReadOnlyList<(Guid DocumentId, Guid SectionId)> sections)
    {
        Give(owner, topicId, sections);
        roofs[topicId] = true;
    }

    public void Down(Guid topicId) => down[topicId] = true;

    internal ITopicMaterial For(ICurrentUser user) => new Caller(this, user);

    private sealed class Caller(TopicMaterialStub stub, ICurrentUser user) : ITopicMaterial
    {
        public Task<IReadOnlyList<(Guid DocumentId, Guid SectionId)>?> SectionsAsync(Guid topicId, CancellationToken cancellationToken) =>
            AnswerAsync(topicId, orSubtopics: false);

        public Task<IReadOnlyList<(Guid DocumentId, Guid SectionId)>?> SectionsOrSubtopicsAsync(Guid topicId, CancellationToken cancellationToken) =>
            AnswerAsync(topicId, orSubtopics: true);

        private Task<IReadOnlyList<(Guid DocumentId, Guid SectionId)>?> AnswerAsync(Guid topicId, bool orSubtopics)
        {
            stub.Asked.Enqueue(topicId);
            if (stub.down.ContainsKey(topicId))
            {
                throw new TopicMaterialUnavailableException(new HttpRequestException("Knowledge is down."));
            }

            if (!stub.topics.TryGetValue(topicId, out var topic) || topic.Owner != user.Id)
            {
                return Task.FromResult<IReadOnlyList<(Guid DocumentId, Guid SectionId)>?>(null);
            }

            return Task.FromResult<IReadOnlyList<(Guid DocumentId, Guid SectionId)>?>(!orSubtopics && stub.roofs.ContainsKey(topicId) ? [] : topic.Sections);
        }
    }
}