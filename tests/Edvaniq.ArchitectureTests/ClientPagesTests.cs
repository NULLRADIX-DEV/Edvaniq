using Edvaniq.Client.UI.Pages;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;

namespace Edvaniq.ArchitectureTests;

// #313: every page wants a login unless it shows nothing of a user
public class ClientPagesTests
{
    // every page a visitor reaches without an account, with the reason it may
    private static readonly Dictionary<string, string> OpenPages = new()
    {
        ["/"] = "shows the user's plan only inside its signed in part",
        ["/login"] = "signing in comes before any login",
        ["/registrieren"] = "creating an account comes before any login",
        ["/konto/bestaetigen"] = "the link from the mail confirms an account before its first login",
        ["/konto/passwort-vergessen"] = "someone who forgot the password can't sign in",
        ["/konto/passwort-neu"] = "the link from the reset mail sets a new password",
        ["/konto/loeschung"] = "after the deletion there is no account left to sign in with",
        ["/nutzungsbedingungen"] = "terms, the same for everyone",
        ["/datenschutz"] = "privacy notice, the same for everyone",
        ["/ki-kennzeichnung"] = "how to spot text of the AI, the same for everyone",
        ["/open-source"] = "license list, the same for everyone",
        ["/bausteine"] = "the design system's parts with sample text",
        ["/not-found"] = "says only that a page is missing",
    };

    [Fact]
    public void EveryPage_WantsALogin_OrIsKnownToBeOpen() =>
        Assert.Equal(OpenPages.Keys.Order(), OpenRoutes(typeof(Home).Assembly.GetTypes()).Order());

    [Fact]
    public void AnOpenPage_IsReported() =>
        Assert.Equal(["/offen"], OpenRoutes([typeof(OpenPage), typeof(PrivatePage), typeof(string)]));

    private static IEnumerable<string> OpenRoutes(IEnumerable<Type> types) =>
        types
            .Where(type => !type.IsDefined(typeof(AuthorizeAttribute), inherit: true))
            .SelectMany(type => type.GetCustomAttributes(typeof(RouteAttribute), inherit: false).Cast<RouteAttribute>())
            .Select(route => route.Template);

    [Route("/offen")]
    private sealed class OpenPage : ComponentBase;

    [Route("/geschlossen")]
    [Authorize]
    private sealed class PrivatePage : ComponentBase;
}