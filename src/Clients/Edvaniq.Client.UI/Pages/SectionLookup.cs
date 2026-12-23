using Edvaniq.Client.Core;

namespace Edvaniq.Client.UI.Pages;

// Asks once per document and page, again only after a failure
public sealed class SectionLookup(ITopicDirectory directory)
{
    private readonly Dictionary<Guid, Task<CallOutcome<IReadOnlyList<DocumentSectionInfo>>>> sections = [];

    public async Task<CallOutcome<IReadOnlyList<DocumentSectionInfo>>> ListAsync(Guid documentId, CancellationToken cancellationToken)
    {
        if (!sections.TryGetValue(documentId, out var call))
        {
            call = directory.DocumentSectionsAsync(documentId, cancellationToken);
            sections[documentId] = call;
        }

        var outcome = await call;
        if (outcome.Result is not (CallResult.Ok or CallResult.NotFound))
        {
            sections.Remove(documentId);
        }

        return outcome;
    }
}