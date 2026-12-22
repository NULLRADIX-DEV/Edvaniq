using Microsoft.JSInterop;

namespace Edvaniq.Client.UI.Shell;

// Puts the focus on the page heading if the element that had it is gone.
public static class LostFocus
{
    public const string Module = "./_content/Edvaniq.Client.UI/lost-focus.js";

    public static async Task RescueAsync(IJSRuntime js)
    {
        try
        {
            await using var module = await js.InvokeAsync<IJSObjectReference>("import", Module);
            await module.InvokeVoidAsync("rescue");
        }
        catch (Exception exception) when (exception is JSException or JSDisconnectedException or InvalidOperationException)
        {
            // no script, the next Tab starts at the top
        }
    }
}