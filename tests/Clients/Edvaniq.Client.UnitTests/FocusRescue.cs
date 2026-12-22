using Bunit;

using Edvaniq.Client.UI.Shell;

namespace Edvaniq.Client.UnitTests;

internal static class FocusRescue
{
    // Strict mode has to allow the call, the browser tests check the focus.
    public static JSRuntimeInvocationHandler AllowFocusRescue(this BunitJSInterop interop)
    {
        var rescue = interop.SetupModule(LostFocus.Module).SetupVoid("rescue");
        rescue.SetVoidResult();
        return rescue;
    }
}