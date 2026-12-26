using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.JSInterop;

namespace Edvaniq.Client.UI.Markdown;

// Blazor holds only the element with the source text, formula.js draws into its shadow root.
public sealed class FormulaView : ComponentBase
{
    public const string Module = "./_content/Edvaniq.Client.UI/formula.js";

    // What fits next to an option on a phone 320 px wide
    public const double LineWidth = 12;

    [Inject]
    private IJSRuntime JS { get; set; } = default!;

    [Parameter, EditorRequired]
    public FormulaNode Root { get; set; } = default!;

    [Parameter, EditorRequired]
    public string Source { get; set; } = "";

    // On a line of its own, where it can scroll
    [Parameter]
    public bool IsBlock { get; set; }

    // Inside a label or a button, whose name is flat text
    [Parameter]
    public bool Inline { get; set; }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        if (IsBlock)
        {
            builder.OpenElement(0, "span");
            builder.AddAttribute(1, "class", "formula-block");
            builder.AddAttribute(2, "role", "group");
            builder.AddAttribute(3, "aria-label", "Formel");
            builder.AddAttribute(4, "tabindex", "0");
        }

        builder.OpenElement(5, "math-formula");
        builder.AddAttribute(6, "data-formula", Root.ToJson());
        builder.AddAttribute(7, "data-display", IsBlock ? "block" : "inline");
        if (Inline)
        {
            builder.AddAttribute(8, "role", "math");
            builder.AddAttribute(9, "aria-label", Root.Spoken);
        }

        builder.AddContent(10, Source);
        builder.CloseElement();
        if (IsBlock)
        {
            builder.CloseElement();
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
        {
            return;
        }

        try
        {
            await using var module = await JS.InvokeAsync<IJSObjectReference>("import", Module);
        }
        catch (Exception exception) when (exception is JSException or JSDisconnectedException or InvalidOperationException)
        {
            // no script, the source text stays
        }
    }
}