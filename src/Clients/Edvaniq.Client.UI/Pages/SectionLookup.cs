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
            call = directory.DocumentSectionsAsync(documentId, CancellationToken.None);
            sections[documentId] = call;
        }

        // Several cards share the call, one that closes only stops waiting
        var outcome = await call.WaitAsync(cancellationToken);
        if (outcome.Result is not (CallResult.Ok or CallResult.NotFound) && sections.GetValueOrDefault(documentId) == call)
        {
            sections.Remove(documentId);
        }

        return outcome;
    }
}