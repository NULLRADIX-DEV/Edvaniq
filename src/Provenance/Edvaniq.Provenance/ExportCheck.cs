using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Edvaniq.Provenance;

public enum ExportVerdict
{
    Genuine,
    NoExport,
    Unsigned,
    UnknownKey,
    WrongSignature,
    FilesDiffer,
}

// Differences names every file that was changed, removed or added.
public sealed record ExportCheckResult(ExportVerdict Verdict, ExportOrigin? Origin = null, DateTimeOffset? SignedAt = null, IReadOnlyList<string>? Differences = null);

// Checks an ECDSA signature over P-256 and SHA-256, r and s joined. .NET can't do that in a browser.
public delegate ValueTask<bool> SignatureCheck(ExportKey key, byte[] content, byte[] signature);

// Checks the ZIP of an export against the keys the caller trusts, never against one from the ZIP.
public static class ExportCheck
{
    public static async Task<ExportCheckResult> RunAsync(Stream zip, IReadOnlyCollection<ExportKey> trusted, SignatureCheck verify)
    {
        try
        {
            using var archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
            return await RunAsync(archive, trusted, verify);
        }
        catch (InvalidDataException)
        {
            return new(ExportVerdict.NoExport);
        }
    }

    private static async Task<ExportCheckResult> RunAsync(ZipArchive archive, IReadOnlyCollection<ExportKey> trusted, SignatureCheck verify)
    {
        var entries = archive.Entries.ToLookup(entry => entry.FullName, StringComparer.Ordinal);
        if (Content(entries[ExportOrigin.FileName]) is not { } json || ExportOrigin.Read(json) is not { } origin)
        {
            return new(ExportVerdict.NoExport);
        }

        if (!entries.Contains(ExportSignature.FileName))
        {
            return new(ExportVerdict.Unsigned);
        }

        if (Content(entries[ExportSignature.FileName]) is not { } text || ExportSignature.Read(Encoding.ASCII.GetString(text)) is not { } signature)
        {
            return new(ExportVerdict.WrongSignature);
        }

        if (trusted.FirstOrDefault(key => key.Id == signature.KeyId) is not { } key)
        {
            return new(ExportVerdict.UnknownKey);
        }

        if (!signature.Origin.AsSpan().SequenceEqual(json) || !await verify(key, Encoding.ASCII.GetBytes(signature.SignedText), signature.Value))
        {
            return new(ExportVerdict.WrongSignature);
        }

        var differences = Differences(entries, origin);
        return new(differences.Count == 0 ? ExportVerdict.Genuine : ExportVerdict.FilesDiffer, origin, signature.SignedAt, differences);
    }

    private static List<string> Differences(ILookup<string, ZipArchiveEntry> entries, ExportOrigin origin)
    {
        var listed = origin.Files.ToLookup(file => file.Name, file => file.Sha256, StringComparer.Ordinal);
        return [.. entries.Select(entry => entry.Key).Where(name => name is not (ExportOrigin.FileName or ExportSignature.FileName))
            .Union(listed.Select(file => file.Key), StringComparer.Ordinal)
            .Where(name => listed[name].Count() != 1 || entries[name].Count() != 1 || Hash(entries[name].Single()) != listed[name].Single())
            .Order(StringComparer.Ordinal)];
    }

    // Null if the bytes are damaged.
    private static string? Hash(ZipArchiveEntry entry)
    {
        try
        {
            using var content = entry.Open();
            return Convert.ToHexStringLower(SHA256.HashData(content));
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    // Null unless there is exactly one, of a size that can be ours.
    private static byte[]? Content(IEnumerable<ZipArchiveEntry> entries)
    {
        if (entries.Take(2).ToList() is not [var entry])
        {
            return null;
        }

        // In Base64 the signature is a third longer than the list.
        using var content = entry.Open();
        var bytes = new byte[(ExportOrigin.MaxBytes * 3 / 2) + 1];
        var length = content.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        return length == bytes.Length ? null : bytes[..length];
    }
}