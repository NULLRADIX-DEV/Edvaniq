using System.IO.Compression;
using System.Security.Cryptography;

using Edvaniq.Provenance;

namespace Edvaniq.BuildingBlocks.Infrastructure.Export;

// Hashes every file while writing it, some are too big to keep in memory.
internal sealed class ExportZip(Stream output, ExportHeader header)
{
    // Disposing writes the end of the ZIP, only a complete one gets it.
    private readonly ZipArchive zip = new(output, ZipArchiveMode.Create, leaveOpen: true);
    private readonly List<ExportedFile> files = [];

    public void Add(string name, Action<Stream> write)
    {
        using var hash = SHA256.Create();
        using (var target = new CryptoStream(Create(name), hash, CryptoStreamMode.Write))
        {
            write(target);
        }

        files.Add(new ExportedFile(name, Convert.ToHexStringLower(hash.Hash!)));
    }

    public void Finish(IEnumerable<string> aiFields)
    {
        using (var origin = Create(ExportOrigin.FileName))
        {
            origin.Write(ExportOrigin.Of(header.Service, header.CreatedAt, files, aiFields).ToJson());
        }

        zip.Dispose();
    }

    private Stream Create(string name)
    {
        var entry = zip.CreateEntry(name);
        entry.LastWriteTime = header.CreatedAt;
        return entry.Open();
    }
}