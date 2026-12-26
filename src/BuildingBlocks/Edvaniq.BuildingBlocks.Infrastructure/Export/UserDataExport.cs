using System.Data;
using System.IO.Compression;
using System.Reflection;

using Edvaniq.BuildingBlocks.Application;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Edvaniq.BuildingBlocks.Infrastructure.Export;

// Streams everything, memory is tight. Sync because MySql.Data's OpenAsync can hang.
internal sealed partial class UserDataExport<TContext>(
    TContext db,
    ExportPlan plan,
    ExportSource source,
    IEnumerable<IUserExportFiles> files,
    TimeProvider time,
    ILogger<UserDataExport<TContext>> logger) : IUserDataExport
    where TContext : ServiceDbContext
{
    private static readonly MethodInfo WriteRowsOf = typeof(UserDataExport<TContext>)
        .GetMethod(nameof(WriteRows), BindingFlags.NonPublic | BindingFlags.Instance)!;

    public void Write(string userId, Stream output)
    {
        // Both files read the same state, whatever the user does meanwhile.
        using var snapshot = db.Database.BeginTransaction(IsolationLevel.RepeatableRead);
        var header = new ExportHeader(source.Service, userId, time.GetUtcNow().UtcDateTime);
        var uploads = files.SelectMany(entry => entry.Of(userId)).ToList();

        // Disposing writes the end of the ZIP, only a complete one gets it.
        var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        int rows;
        using (var json = new JsonExportWriter(Create(zip, $"{source.Service}.json", header.CreatedAt), header))
        {
            rows = WriteTables(json, userId);
            json.Finish();
        }

        using (var html = new HtmlExportWriter(Create(zip, $"{source.Service}.html", header.CreatedAt), header))
        {
            WriteTables(html, userId);
            html.Finish(uploads);
        }

        foreach (var upload in uploads)
        {
            using var content = upload.Open();
            if (content is null)
            {
                LogMissing(logger, upload.Name);
                continue;
            }

            using var target = Create(zip, $"{ExportHeader.FilesDirectory}/{upload.Name}", header.CreatedAt);
            content.CopyTo(target);
        }

        zip.Dispose();
        LogExported(logger, rows, uploads.Count);
    }

    private int WriteTables(IExportWriter writer, string userId)
    {
        var rows = 0;
        foreach (var table in plan.Tables(db.Model))
        {
            writer.StartTable(table);
            rows += (int)WriteRowsOf.MakeGenericMethod(table.Entity)
                .Invoke(this, BindingFlags.DoNotWrapExceptions, null, [writer, userId], null)!;
            writer.EndTable();
        }

        return rows;
    }

    private int WriteRows<TEntity>(IExportWriter writer, string userId) where TEntity : class
    {
        var rows = 0;
        foreach (var row in plan.RowsOf<TEntity>(db, userId))
        {
            var type = db.Model.FindEntityType(row.GetType())!;
            writer.Row(plan.Columns(type).Select(column =>
            {
                var value = column.PropertyInfo is { } property ? property.GetValue(row) : column.FieldInfo!.GetValue(row);
                return new ExportValue(column.Name, value, plan.IsAiText(row, column.Name, value));
            }));
            rows++;
        }

        return rows;
    }

    private static Stream Create(ZipArchive zip, string name, DateTime createdAt)
    {
        var entry = zip.CreateEntry(name);
        entry.LastWriteTime = createdAt;
        return entry.Open();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Exported {Rows} rows and {Files} files of a user")]
    private static partial void LogExported(ILogger logger, int rows, int files);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The bytes of {File} are gone, the export has only its row")]
    private static partial void LogMissing(ILogger logger, string file);
}

internal sealed record ExportSource(string Service);

internal sealed record ExportHeader(string Service, string UserId, DateTime CreatedAt)
{
    public const string FilesDirectory = "files";
}

internal readonly record struct ExportValue(string Name, object? Value, bool AiGenerated = false);

internal interface IExportWriter
{
    void StartTable(ExportTable table);

    void Row(IEnumerable<ExportValue> values);

    void EndTable();
}