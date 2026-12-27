using System.Globalization;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;

namespace Edvaniq.Client.UI.Pages;

// The key terms of a topic and where its material stands, by document.
public sealed record TopicDetails(
    CallResult Result,
    IReadOnlyList<KeyTermInfo> Terms,
    IReadOnlyList<SourceGroup> Sources,
    CallProblem? Problem = null)
{
    public IReadOnlySet<Guid> AiDocuments { get; init; } = new HashSet<Guid>();

    // A definition quotes its document, so it's the AI's only where the AI wrote that
    public bool IsFromAi(KeyTermInfo term) => term.DocumentId is { } document && AiDocuments.Contains(document);

    public bool HasLearningText { get; init; }

    public static TopicDetails Failed(CallProblem? problem) => new(CallResult.Failed, [], [], problem);

    public static readonly TopicDetails SignedOut = new(CallResult.SignedOut, [], []);
}

// The sections of one document, in their order: pages for a file, the section's number for a pasted text.
public sealed record SourceGroup(string DocumentTitle, IReadOnlyList<string> Places);

// Knowledge names the sections, Content where they stand. One of a deleted document is left out.
public sealed class TopicDetailsLoader(ITopicDirectory directory, IReadOnlyList<DocumentInfo> documents)
{
    private readonly SectionLookup sections = new(directory);

    public async Task<TopicDetails> LoadAsync(Guid topicId, CancellationToken cancellationToken)
    {
        var termsCall = directory.TermsAsync(topicId, cancellationToken);
        var sectionsCall = directory.TopicSectionsAsync(topicId, cancellationToken);
        var terms = await termsCall;
        var topicSections = await sectionsCall;

        if (terms.Result == CallResult.SignedOut || topicSections.Result == CallResult.SignedOut)
        {
            return TopicDetails.SignedOut;
        }

        if (terms.Result != CallResult.Ok)
        {
            return TopicDetails.Failed(terms.Problem);
        }

        if (topicSections.Result != CallResult.Ok)
        {
            return TopicDetails.Failed(topicSections.Problem);
        }

        var groups = new List<SourceGroup>();
        foreach (var document in documents)
        {
            var wanted = topicSections.Value!.Where(section => section.DocumentId == document.Id).Select(section => section.SectionId).ToHashSet();
            if (wanted.Count == 0)
            {
                continue;
            }

            var where = await sections.ListAsync(document.Id, cancellationToken);
            switch (where.Result)
            {
                case CallResult.Ok:
                    var places = where.Value!
                        .Where(section => wanted.Contains(section.SectionId))
                        .OrderBy(section => section.Position)
                        .Select(Place)
                        .ToList();
                    if (places.Count > 0)
                    {
                        groups.Add(new SourceGroup(document.Title, places));
                    }

                    break;
                case CallResult.NotFound:
                    break;
                case CallResult.SignedOut:
                    return TopicDetails.SignedOut;
                default:
                    return TopicDetails.Failed(where.Problem);
            }
        }

        var fromAi = documents.Where(document => DocumentOrigins.IsSynthetic(document.Origin)).Select(document => document.Id).ToHashSet();
        return new TopicDetails(CallResult.Ok, terms.Value!, groups)
        {
            AiDocuments = fromAi,
            HasLearningText = topicSections.Value!.Any(section => fromAi.Contains(section.DocumentId)),
        };
    }

    public static string Place(DocumentSectionInfo section) => section switch
    {
        { PageFrom: { } from, PageTo: { } to } when to > from => string.Format(CultureInfo.InvariantCulture, FeedbackTexts.TopicDirectory.Pages, from, to),
        { PageFrom: { } page } => string.Format(CultureInfo.InvariantCulture, FeedbackTexts.TopicDirectory.Page, page),
        _ => string.Format(CultureInfo.InvariantCulture, FeedbackTexts.TopicDirectory.Section, section.Position + 1),
    };
}