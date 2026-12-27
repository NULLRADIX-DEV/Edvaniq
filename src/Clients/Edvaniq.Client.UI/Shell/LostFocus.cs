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

    // Null without the script
    public static async Task<IJSObjectReference?> HoldAsync(IJSRuntime js)
    {
        try
        {
            await using var module = await js.InvokeAsync<IJSObjectReference>("import", Module);
            return await module.InvokeAsync<IJSObjectReference>("hold");
        }
        catch (Exception exception) when (exception is JSException or JSDisconnectedException or InvalidOperationException)
        {
            return null;
        }
    }

    // False when the element is gone or nothing had the focus
    public static async Task<bool> RestoreAsync(IJSObjectReference? held)
    {
        if (held is null)
        {
            return false;
        }

        try
        {
            return await held.InvokeAsync<bool>("restore");
        }
        catch (Exception exception) when (exception is JSException or JSDisconnectedException or InvalidOperationException)
        {
            return false;
        }
    }

    public static async Task ReleaseAsync(IJSObjectReference? held)
    {
        try
        {
            if (held is not null)
            {
                await held.DisposeAsync();
            }
        }
        catch (JSDisconnectedException)
        {
            // The page is gone, and the element with it.
        }
    }
}