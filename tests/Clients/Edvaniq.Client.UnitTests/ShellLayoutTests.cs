using System.Security.Claims;

using Bunit;
using Bunit.TestDoubles;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Shell;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// The shell has to work with the keyboard alone: a skip link to the content, a button that says whether the rest of the
// navigation is open, Escape to close it again.
public sealed class ShellLayoutTests : BunitContext
{
    private readonly FakeWebSession session = new();
    private readonly BunitAuthorizationContext authorization;
    private FakeBackendStatus backend = new(true);
    private FakeAccountProfile profile = new("Lernfuchs");

    public ShellLayoutTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton<IBackendStatus>(_ => backend);
        Services.AddSingleton<IWebSession>(session);
        Services.AddSingleton<IAccountConfirmations>(new FakeAccountConfirmations());
        Services.AddSingleton<IAccountProfile>(_ => profile);
        authorization = AddAuthorization();
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
    }

    [Fact]
    public void SignedOut_TheNavigationLeadsToTheLogin()
    {
        var shell = RenderShell();

        Assert.Equal(["Start", "Registrieren", "Anmelden"], shell.FindAll("nav#shell-nav a").Select(link => link.TextContent));
        Assert.Equal("Anmelden", shell.Find("nav#shell-nav a[href='login']").TextContent);
        Assert.Empty(shell.FindAll("nav#shell-nav button"));
    }

    // After the logout the client loads afresh from the start page, so nothing of the signed-in pages stays.
    [Fact]
    public void SignedIn_TheNavigationSignsOut()
    {
        authorization.SetAuthorized("signed-in");
        var shell = RenderShell();
        Assert.Empty(shell.FindAll("nav#shell-nav a[href='login']"));

        shell.Find("nav#shell-nav button.shell-nav-action").Click();

        Assert.Equal(1, session.Logouts);
        var navigation = Services.GetRequiredService<BunitNavigationManager>();
        var last = navigation.History.First();
        Assert.Equal("", last.Uri);
        Assert.True(last.Options.ForceLoad);
    }

    // #255: the pseudonym stands right before the logout, as plain text.
    [Fact]
    public void SignedIn_ShowsTheName_BeforeSigningOut()
    {
        authorization.SetAuthorized("signed-in").SetClaims(new Claim(SessionAuthenticationState.AccountClaim, "key-1"));

        var shell = RenderShell();

        var name = shell.Find("nav#shell-nav li.shell-nav-name");
        Assert.Equal("Angemeldet als Lernfuchs", name.TextContent);
        Assert.Equal("Angemeldet als ", name.QuerySelector(".visually-hidden")!.TextContent);
        Assert.NotNull(name.NextElementSibling?.QuerySelector("button.shell-nav-action"));
        Assert.Equal(["key-1"], profile.Asked);
    }

    [Fact]
    public void WithoutAName_TheShellShowsNoNameAndNoHint()
    {
        profile = new FakeAccountProfile();
        authorization.SetAuthorized("signed-in").SetClaims(new Claim(SessionAuthenticationState.AccountClaim, "key-1"));

        var shell = RenderShell();

        Assert.Empty(shell.FindAll(".shell-nav-name"));
        Assert.Equal("Seite", shell.Find("main").TextContent.Trim());
        Assert.NotNull(shell.Find("button.shell-nav-action"));
    }

    // A page change keeps the layout and asks for the name no second time.
    [Fact]
    public void Navigating_AsksForTheNameOnce()
    {
        authorization.SetAuthorized("signed-in").SetClaims(new Claim(SessionAuthenticationState.AccountClaim, "key-1"));
        var shell = RenderShell();

        Services.GetRequiredService<NavigationManager>().NavigateTo("/plan");
        Services.GetRequiredService<NavigationManager>().NavigateTo("/themen");
        shell.Render();

        Assert.Equal(["key-1"], profile.Asked);
    }

    [Fact]
    public void SignedIn_WhilePrerendering_AsksForNoName()
    {
        authorization.SetAuthorized("signed-in").SetClaims(new Claim(SessionAuthenticationState.AccountClaim, "key-1"));
        SetRendererInfo(new RendererInfo("Static", isInteractive: false));

        var shell = RenderShell();

        Assert.Empty(shell.FindAll(".shell-nav-name"));
        Assert.Empty(profile.Asked);
    }

    // Until the runtime has loaded, a button would do nothing.
    [Fact]
    public void SignedIn_WhilePrerendering_ShowsNoButton()
    {
        authorization.SetAuthorized("signed-in");
        SetRendererInfo(new RendererInfo("Static", isInteractive: false));

        var shell = RenderShell();

        Assert.Empty(shell.FindAll("nav#shell-nav button"));
    }

    [Fact]
    public void SkipLink_ComesFirst_AndLeadsToTheContent()
    {
        var shell = RenderShell();

        var skipLink = shell.Find("a");
        Assert.Equal("Zum Inhalt springen", skipLink.TextContent);
        Assert.Equal("#main", skipLink.GetAttribute("href"));
        Assert.Equal("-1", shell.Find("main#main").GetAttribute("tabindex"));
    }

    // With <base href="/"> a bare "#main" would lead from any page back to the start page.
    [Fact]
    public void SkipLink_StaysOnTheCurrentPage()
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo("/plan?tag=heute#oben");

        var shell = RenderShell();

        Assert.Equal("plan?tag=heute#main", shell.Find("a.skip-link").GetAttribute("href"));
    }

    [Fact]
    public void MenuButton_OpensAndClosesTheRest()
    {
        authorization.SetAuthorized("signed-in");
        var shell = RenderShell();
        var button = shell.Find("button.shell-menu-button");
        Assert.Equal("Mehr", button.TextContent);
        Assert.Equal("shell-more", button.GetAttribute("aria-controls"));
        Assert.Equal("false", button.GetAttribute("aria-expanded"));
        Assert.DoesNotContain("open", shell.Find("nav#shell-nav").ClassList);

        button.Click();

        Assert.Equal("true", shell.Find("button.shell-menu-button").GetAttribute("aria-expanded"));
        Assert.Contains("open", shell.Find("nav#shell-nav").ClassList);

        shell.Find("button.shell-menu-button").Click();

        Assert.Equal("false", shell.Find("button.shell-menu-button").GetAttribute("aria-expanded"));
    }

    // Right after opening, the focus is still on the menu button, so Escape has to work there too.
    [Theory]
    [InlineData("button.shell-menu-button")]
    [InlineData("nav#shell-nav a")]
    public void Escape_ClosesTheMenu_AndPutsTheFocusBackOnTheButton(string focused)
    {
        authorization.SetAuthorized("signed-in");
        var shell = RenderShell();
        shell.Find("button.shell-menu-button").Click();

        shell.Find(focused).KeyDown(new KeyboardEventArgs { Key = "Escape" });

        Assert.Equal("false", shell.Find("button.shell-menu-button").GetAttribute("aria-expanded"));
        JSInterop.VerifyFocusAsyncInvoke();
    }

    [Fact]
    public void AClickBesideTheMenu_ClosesIt()
    {
        authorization.SetAuthorized("signed-in");
        var shell = RenderShell();
        Assert.Empty(shell.FindAll(".shell-backdrop"));
        shell.Find("button.shell-menu-button").Click();

        shell.Find(".shell-backdrop").Click();

        Assert.Equal("false", shell.Find("button.shell-menu-button").GetAttribute("aria-expanded"));
        Assert.Empty(shell.FindAll(".shell-backdrop"));
    }

    [Fact]
    public void Navigating_ClosesTheMenu()
    {
        authorization.SetAuthorized("signed-in");
        var shell = RenderShell();
        shell.Find("button.shell-menu-button").Click();

        Services.GetRequiredService<NavigationManager>().NavigateTo("/plan");

        shell.WaitForAssertion(() =>
            Assert.Equal("false", shell.Find("button.shell-menu-button").GetAttribute("aria-expanded")));
    }

    [Fact]
    public void CurrentPage_IsMarkedForScreenReaders()
    {
        var shell = RenderShell();

        var start = shell.Find("nav#shell-nav a");
        Assert.Equal("page", start.GetAttribute("aria-current"));
        Assert.Contains("active", start.ClassList);
    }

    // What one needs every day stands in the bar, the rest one step away (#281, #471).
    [Fact]
    public void Navigation_LeadsToEveryPart()
    {
        authorization.SetAuthorized("signed-in");
        var shell = RenderShell();

        Assert.Equal(["", "plan", "themen", "karten"], Links(".shell-tabs a"));
        Assert.Equal(["lernziele", "themen/verzeichnis", "einstellungen", "systemstatus"], Links("#shell-more a"));
        Assert.Equal("Themenverzeichnis", shell.Find("nav#shell-nav a[href='themen/verzeichnis']").TextContent);

        IEnumerable<string?> Links(string selector) => shell.FindAll(selector).Select(link => link.GetAttribute("href"));
    }

    // The directory lies below the topics, only one of them is the current page
    [Theory]
    [InlineData("themen", "themen")]
    [InlineData("themen?ziel=1", "themen")]
    [InlineData("themen/5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50/ueben", "themen")]
    [InlineData("themen/verzeichnis", "themen/verzeichnis")]
    [InlineData("themen/verzeichnis/", "themen/verzeichnis")]
    [InlineData("Themen/Verzeichnis?thema=1#liste", "themen/verzeichnis")]
    [InlineData("karten", "karten")]
    [InlineData("karten/lernen", "karten")]
    public void OnlyOneEntry_IsTheCurrentPage(string path, string entry)
    {
        authorization.SetAuthorized("signed-in");
        var shell = RenderShell();

        Services.GetRequiredService<NavigationManager>().NavigateTo(path);

        shell.WaitForAssertion(() => Assert.Equal([entry], shell.FindAll("nav#shell-nav [aria-current=page]").Select(link => link.GetAttribute("href"))));
        Assert.Equal([entry], shell.FindAll("nav#shell-nav a.active").Select(link => link.GetAttribute("href")));
    }

    // Imprint, privacy notice and open source notices are one click away from every page, before the runtime has
    // loaded too.
    [Fact]
    public void Footer_LeadsToTheLegalPages()
    {
        SetRendererInfo(new RendererInfo("Static", isInteractive: false));

        var shell = RenderShell();

        var links = shell.FindAll("footer a");
        Assert.Equal(["Impressum", "Nutzungsbedingungen", "Datenschutz", "KI-Kennzeichnung", "Open Source"], links.Select(link => link.TextContent));
        Assert.Equal([Imprint.Url, "nutzungsbedingungen", "datenschutz", "ki-kennzeichnung", "open-source"], links.Select(link => link.GetAttribute("href")));
    }

    [Fact]
    public void WhilePrerendering_NothingIsChecked()
    {
        SetRendererInfo(new RendererInfo("Static", isInteractive: false));

        var shell = RenderShell();

        Assert.Equal(0, backend.Checks);
        Assert.Empty(shell.FindAll("[role=status]"));
    }

    [Fact]
    public void InTheBrowser_TheBackendIsChecked()
    {
        RenderShell();

        Assert.Equal(1, backend.Checks);
    }

    // On a phone the runtime may take seconds to load. A button would do nothing until then, a link to the list does.
    [Fact]
    public void WhilePrerendering_ALinkOpensTheRest()
    {
        authorization.SetAuthorized("signed-in");
        Services.GetRequiredService<NavigationManager>().NavigateTo("/plan");
        SetRendererInfo(new RendererInfo("Static", isInteractive: false));

        var shell = RenderShell();

        Assert.Empty(shell.FindAll("button.shell-menu-button"));
        Assert.Equal("plan#shell-more", shell.Find("a.shell-menu-link").GetAttribute("href"));
        Assert.DoesNotContain("ready", shell.Find(".shell").ClassList);
    }

    [Fact]
    public void AfterASuccessfulRetry_TheFocusMovesToTheContent()
    {
        backend = new FakeBackendStatus(false, true);
        var shell = RenderShell();

        shell.Find(".backend-banner button").Click();

        JSInterop.VerifyFocusAsyncInvoke();
    }

    private IRenderedComponent<ShellLayout> RenderShell() =>
        Render<ShellLayout>(parameters => parameters
            .Add(layout => layout.Body, (RenderFragment)(builder => builder.AddMarkupContent(0, "<h1>Seite</h1>"))));
}