using Edvaniq.Client.Core;

namespace Edvaniq.Client.UI.Pages;

// Why a document is not deleted yet (#533)
public sealed record DeletionProblem(DeletionProblemKind Kind, IReadOnlyList<string>? Messages = null, CallProblem? Trace = null);

public enum DeletionProblemKind
{
    StillThere,
    Unclear,
    Limited,
}