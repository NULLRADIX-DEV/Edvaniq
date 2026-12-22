using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Edvaniq.Services.Content.Domain;

// #530: a file counts by its bytes, a pasted text by its words and lines.
public static partial class MaterialHash
{
    public const int Length = 64;

    public static string OfText(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("text:" + Normalize(text))));

    // Fed with the bytes of a file as they are stored, Finish gives its hash.
    public static IncrementalHash ForFile()
    {
        var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("file:"u8);
        return hash;
    }

    public static string Finish(IncrementalHash hash) => Convert.ToHexStringLower(hash.GetHashAndReset());

    // Line ends, extra blanks and blank lines don't count, letters and punctuation do.
    public static string Normalize(string text)
    {
        var lines = text.Normalize(NormalizationForm.FormC).ReplaceLineEndings("\n").Split('\n')
            .Select(line => Blanks().Replace(line, " ").Trim());
        return BlankLines().Replace(string.Join('\n', lines), "\n\n").Trim();
    }

    [GeneratedRegex("[ \t]+")]
    private static partial Regex Blanks();

    [GeneratedRegex("\n{3,}")]
    private static partial Regex BlankLines();
}