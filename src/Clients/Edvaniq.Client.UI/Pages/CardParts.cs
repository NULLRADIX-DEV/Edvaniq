using Microsoft.AspNetCore.Components;

namespace Edvaniq.Client.UI.Pages;

internal static class CardParts
{
    public static RenderFragment Heading(int level, string css, RenderFragment content) => builder =>
    {
        builder.OpenElement(0, $"h{Math.Clamp(level, 2, 6)}");
        builder.AddAttribute(1, "class", css);
        builder.AddContent(2, content);
        builder.CloseElement();
    };
}