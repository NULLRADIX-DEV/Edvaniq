using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Testing;

public static class TableChecksums
{
    // One checksum per table, any added, changed or deleted row changes it.
    public static IReadOnlyDictionary<string, long> Of(DbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);

        var tables = db.Model.GetEntityTypes().Select(type => type.GetTableName()).OfType<string>().Distinct();
        db.Database.OpenConnection();
        using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = $"CHECKSUM TABLE {string.Join(", ", tables.Select(table => $"`{table}`"))}";
        using var reader = command.ExecuteReader();
        var checksums = new Dictionary<string, long>();
        while (reader.Read())
        {
            checksums.Add(reader.GetString(0), reader.GetInt64(1));
        }

        return checksums;
    }
}