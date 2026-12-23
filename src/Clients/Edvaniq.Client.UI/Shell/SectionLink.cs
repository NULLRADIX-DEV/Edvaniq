using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;

namespace Edvaniq.Client.UI.Shell;

// A NavLink also marks every page below its own, this one leaves out a page with an entry of its own
public sealed class SectionLink : NavLink
{
    [Inject]
    private NavigationManager Navigation { get; set; } = default!;

    // Relative to the base, like href
    [Parameter, EditorRequired]
    public string Except { get; set; } = "";

    protected override bool ShouldMatch(string uriAbsolute) => base.ShouldMatch(uriAbsolute) && !IsExcept(uriAbsolute);

    private bool IsExcept(string uriAbsolute)
    {
        var path = Navigation.ToBaseRelativePath(uriAbsolute).Split('?', '#')[0].TrimEnd('/');
        return path.Equals(Except, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(Except + "/", StringComparison.OrdinalIgnoreCase);
    }
}