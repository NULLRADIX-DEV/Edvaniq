using System.Runtime.CompilerServices;

using Bunit;

namespace Edvaniq.Client.UnitTests;

internal static class WaitTimeout
{
    // One second is too short on a busy machine, a wait that works out ends early anyway
    [ModuleInitializer]
    internal static void Extend() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);
}