namespace Edvaniq.Web.AccessibilityTests;

// The visitor's browser talks to the web host and nobody else: no tracker, no font or script from another server. The
// privacy notice promises that, so every page is loaded until the client runs and nothing it requested may leave the
// host. A link to another site, like the imprint, is not a request until someone follows it.
public sealed class ThirdPartyTests(WebShell shell)
{
    public static readonly string[] PublicPages =
    [
        "/", "/login", "/registrieren", "/konto/bestaetigen", "/konto/passwort-vergessen", "/konto/passwort-neu", "/konto/loeschung",
        "/nutzungsbedingungen", "/datenschutz", "/ki-kennzeichnung", "/open-source", "/bausteine", "/there-is-no-such-page",
    ];

    public static TheoryData<string> Pages { get; } = [.. PublicPages];

    [Theory]
    [MemberData(nameof(Pages))]
    public async Task Page_LoadsNothingFromAnotherHost(string path)
    {
        await using var page = await shell.OpenAsync(shell.Address, path, WebShell.DesktopWidth);

        AssertOnlyTheHost(page);
    }

    [Theory]
    [InlineData("/systemstatus")]
    [InlineData("/themen")]
    [InlineData("/themen/5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50/ueben")]
    public async Task SignedInPage_LoadsNothingFromAnotherHost(string path)
    {
        await using var page = await shell.OpenSignedInAsync(path, WebShell.DesktopWidth);

        AssertOnlyTheHost(page);
    }

    private void AssertOnlyTheHost(ShellPage page)
    {
        var host = new Uri(shell.Address).Authority;
        var elsewhere = page.Requests
            .Select(url => new Uri(url))
            .Where(url => url.Scheme is "http" or "https" && url.Authority != host)
            .ToList();

        Assert.NotEmpty(page.Requests);
        Assert.Empty(elsewhere);
    }
}