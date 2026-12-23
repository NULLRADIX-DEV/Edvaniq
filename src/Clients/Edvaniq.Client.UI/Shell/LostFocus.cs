using Microsoft.JSInterop;

namespace Edvaniq.Client.UI.Shell;

// Puts a lost focus on the element with the id, else on data-focus-rescue or the page heading.
public static class LostFocus
{
    public const string Module = "./_content/Edvaniq.Client.UI/lost-focus.js";

    public static async Task RescueAsync(IJSRuntime js, string? id = null)
    {
        try
        {
            await using var module = await js.InvokeAsync<IJSObjectReference>("import", Module);
            await module.InvokeVoidAsync("rescue", id is null ? [] : [id]);
        }
        catch (Exception exception) when (exception is JSException or JSDisconnectedException or InvalidOperationException)
        {
            // no script, the next Tab starts at the top
        }
    }
}