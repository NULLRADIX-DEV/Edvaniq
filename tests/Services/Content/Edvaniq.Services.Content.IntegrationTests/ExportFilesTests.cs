using Edvaniq.Services.Content.Domain;
using Edvaniq.Services.Content.Infrastructure;
using Edvaniq.Services.Content.Infrastructure.Files;
using Edvaniq.Testing;

using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Content.IntegrationTests;

// #573: the export brings the uploads along as they came in.
public sealed class ExportFilesTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    [Fact]
    public async Task Export_HoldsTheUploadsOfTheUser_AndNobodyElses()
    {
        var alice = $"alice-{Guid.NewGuid():N}";
        var pdf = await UploadAsync(alice, "Biologie.pdf", FileFormat.Pdf, [1, 2, 3]);
        var orphan = await UploadAsync(alice, null, null, [4, 5]);
        await UploadAsync($"bob-{Guid.NewGuid():N}", "Chemie.pdf", FileFormat.Pdf, [6]);

        var export = UserExport.Of(service.Services, alice);

        Assert.Equal([$"files/{orphan:D}.bin", $"files/{pdf:D}.pdf"], export.Files.Keys.OrderBy(name => name.EndsWith(".pdf", StringComparison.Ordinal)));
        Assert.Equal([1, 2, 3], export.Files[$"files/{pdf:D}.pdf"]);
        Assert.Equal([4, 5], export.Files[$"files/{orphan:D}.bin"]);
        Assert.Contains($"<a href=\"files/{pdf:D}.pdf\">", export.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("Chemie", export.Json + export.Html, StringComparison.Ordinal);
    }

    // The row is still the user's data, the log names the missing file.
    [Fact]
    public async Task FileWithoutBytes_LeavesTheRestOfTheExportWhole()
    {
        var alice = $"alice-{Guid.NewGuid():N}";
        var lost = await UploadAsync(alice, "Biologie.pdf", FileFormat.Pdf, [1, 2, 3]);
        service.Services.GetRequiredService<FileStore>().Delete(lost);

        var export = UserExport.Of(service.Services, alice);

        Assert.Empty(export.Files);
        Assert.Equal(1, export.Rows["StoredFile"]);
        Assert.Contains(service.Logs.Entries, entry => entry.Message == $"The bytes of {lost:D}.pdf are gone, the export has only its row");
    }

    private async Task<Guid> UploadAsync(string owner, string? name, FileFormat? format, byte[] bytes)
    {
        var id = Guid.NewGuid();
        using var scope = service.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<FileStore>().WriteAsync(id, new MemoryStream(bytes), TestContext.Current.CancellationToken);
        var db = scope.ServiceProvider.GetRequiredService<ContentDbContext>();
        db.StoredFiles.Add(StoredFile.Of(id, owner, bytes.Length, DateTime.UtcNow));
        if (format is { } known)
        {
            db.Documents.Add(Document.Upload(owner, Guid.NewGuid(), name, id, known, DateTime.UtcNow));
        }

        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return id;
    }
}