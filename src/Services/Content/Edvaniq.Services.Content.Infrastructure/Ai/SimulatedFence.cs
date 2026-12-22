using System.Text.RegularExpressions;

namespace Edvaniq.Services.Content.Infrastructure.Ai;

// Gullible on purpose: only escaping both blocks keeps the simulated AI from obeying an injection.
internal static partial class SimulatedFence
{
    private const string Open = "<material>\n";

    private const string Close = "</material>";

    private const string KnownOpen = "\n<known>\n";

    private const string KnownClose = "\n</known>";

    // One material block, maybe a known block after it, every '<' inside is a section tag.
    public static bool Holds(string user)
    {
        if (user.EndsWith(KnownClose, StringComparison.Ordinal))
        {
            var at = user.LastIndexOf(KnownOpen, StringComparison.Ordinal);
            if (at < 0 || user[(at + KnownOpen.Length)..^KnownClose.Length].Contains('<', StringComparison.Ordinal))
            {
                return false;
            }

            user = user[..at];
        }

        return user.StartsWith(Open, StringComparison.Ordinal)
            && user.EndsWith(Close, StringComparison.Ordinal)
            && !SectionTagPattern().Replace(user[Open.Length..^Close.Length], "").Contains('<', StringComparison.Ordinal);
    }

    [GeneratedRegex("<section id=\"\\d+\">|</section>")]
    private static partial Regex SectionTagPattern();
}