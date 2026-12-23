using Edvaniq.Services.Content.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Content.IntegrationTests;

// The migrations fit the model and apply to a fresh database, a second run changes nothing.
public sealed class MigrationTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    // A model change without its migration fails here and not only during the deploy. Needs no database.
    [Fact]
    public void Migrations_MatchTheModel()
    {
        using var context = new ContentDbContextFactory().CreateDbContext([]);

        Assert.NotEmpty(context.Database.GetMigrations());
        Assert.False(context.Database.HasPendingModelChanges(), "The model has changed without a migration (dotnet ef migrations add).");
    }

    // ServiceFactory migrated a fresh database before the first test.
    [Fact]
    public void Migrate_OnFreshDatabase_AppliesAllMigrations()
    {
        using var scope = service.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<ContentDbContext>().Database;

        Assert.Equal(database.GetMigrations(), database.GetAppliedMigrations());
    }

    // The provider leaves the collation out of ALTER TABLE, so a column that existed before gets it from the migration by hand.
    [Fact]
    public void OwnerIdColumns_AreComparedByteForByte()
    {
        using var scope = service.Services.CreateScope();
        var connection = scope.ServiceProvider.GetRequiredService<ContentDbContext>().Database.GetDbConnection();
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT TABLE_NAME, COLLATION_NAME FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND COLUMN_NAME = 'OwnerId'";
        using var reader = command.ExecuteReader();
        var columns = new List<(string Table, string? Collation)>();
        while (reader.Read())
        {
            columns.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1)));
        }

        Assert.NotEmpty(columns);
        Assert.All(columns, column => Assert.True(column.Collation == "utf8mb4_0900_bin", $"{column.Table}.OwnerId has the collation {column.Collation}."));
    }

    // #1236: down brings the table back as it was, for a step back past this version
    [Fact]
    public void Migrate_DropsTheCards_AndDownBringsThemBack()
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ContentDbContext>();
        Assert.Empty(ColumnsOfCards(db));

        db.GetService<IMigrator>().Migrate(db.Database.GetMigrations().Single(name => name.EndsWith("_CardCopies", StringComparison.Ordinal)));
        Assert.Equal(
            ["Back", "CreatedAt", "DocumentId", "Front", "Id", "ModelId", "OwnerId:utf8mb4_0900_bin", "PromptVersion", "SectionId", "SentAt", "TopicId"],
            ColumnsOfCards(db));

        db.Database.Migrate();
        Assert.Empty(ColumnsOfCards(db));
        Assert.Empty(db.Database.GetPendingMigrations());
    }

    private static List<string> ColumnsOfCards(ContentDbContext db) =>
        [.. db.Database.SqlQuery<string>($"""
            SELECT CONCAT(COLUMN_NAME, IF(COLUMN_NAME = 'OwnerId', CONCAT(':', COLLATION_NAME), '')) AS Value
            FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'Cards'
            """).AsEnumerable().Order(StringComparer.Ordinal)];

    [Fact]
    public void Migrate_RunAgain_ChangesNothing()
    {
        using var scope = service.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<ContentDbContext>().Database;
        var applied = database.GetAppliedMigrations().ToList();

        database.Migrate();

        Assert.Equal(applied, database.GetAppliedMigrations());
        Assert.Empty(database.GetPendingMigrations());
    }
}