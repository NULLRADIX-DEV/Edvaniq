using Edvaniq.BuildingBlocks.Infrastructure.Export;
using Edvaniq.Services.Content.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Content.Infrastructure.Files;

internal sealed class UserExportFiles(ContentDbContext db, FileStore store) : IUserExportFiles
{
    public IReadOnlyList<ExportFile> Of(string userId)
    {
        var documents = db.Documents.IgnoreQueryFilters()
            .Where(document => document.OwnerId == userId && document.FileId != null)
            .Select(document => new { FileId = document.FileId!.Value, document.Title, document.FileFormat })
            .ToList()
            .ToLookup(document => document.FileId);

        // A file without a document counts too, its upload may have failed halfway.
        return [.. db.StoredFiles.IgnoreQueryFilters()
            .Where(file => file.OwnerId == userId)
            .Select(file => file.Id)
            .ToList()
            .Select(id =>
            {
                var document = documents[id].FirstOrDefault();
                var name = $"{id:D}{ExtensionOf(document?.FileFormat)}";
                return new ExportFile(name, document?.Title ?? name, () => store.OpenRead(id));
            })];
    }

    private static string ExtensionOf(FileFormat? format) => format switch
    {
        FileFormat.Pdf => ".pdf",
        FileFormat.Docx => ".docx",
        FileFormat.Text => ".txt",
        FileFormat.Markdown => ".md",
        _ => ".bin",
    };
}