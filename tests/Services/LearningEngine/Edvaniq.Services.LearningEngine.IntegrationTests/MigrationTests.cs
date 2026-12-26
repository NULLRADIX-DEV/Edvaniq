using Edvaniq.Services.LearningEngine.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.LearningEngine.IntegrationTests;

// The migrations fit the model and apply to a fresh database, a second run changes nothing.
public sealed class MigrationTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    // A model change without its migration fails here and not only during the deploy. Needs no database.
    [Fact]
    public void Migrations_MatchTheModel()
    {
        using var context = new LearningEngineDbContextFactory().CreateDbContext([]);

        Assert.NotEmpty(context.Database.GetMigrations());
        Assert.False(context.Database.HasPendingModelChanges(), "The model has changed without a migration (dotnet ef migrations add).");
    }

    // ServiceFactory migrated a fresh database before the first test.
    [Fact]
    public void Migrate_OnFreshDatabase_AppliesAllMigrations()
    {
        using var scope = service.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<LearningEngineDbContext>().Database;

        Assert.Equal(database.GetMigrations(), database.GetAppliedMigrations());
    }

    // The provider leaves the collation out of ALTER TABLE, so a column that existed before gets it from the migration by hand.
    [Fact]
    public void OwnerIdColumns_AreComparedByteForByte()
    {
        using var scope = service.Services.CreateScope();
        var connection = scope.ServiceProvider.GetRequiredService<LearningEngineDbContext>().Database.GetDbConnection();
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

    // #1282: after a rollback the version before keeps reading and writing the column
    [Fact]
    public async Task ResponseTimes_AreCleared_AndTheVersionBeforeStillRuns()
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LearningEngineDbContext>();
        var owner = $"alice-{Guid.NewGuid():N}";
        MigrateTo(db, "_SelfAssessments");
        InsertAsBefore(db, owner, responseTimeMs: 5100);

        MigrateTo(db, "_ResponseTimeUnused");
        Assert.Equal([0], ResponseTimes(db, owner));

        InsertAsBefore(db, owner, responseTimeMs: 900);
        await service.AddRecordAsync(owner);
        Assert.Equal([0, 0, 900], ResponseTimes(db, owner));

        db.Database.Migrate();
        Assert.Empty(db.Database.GetPendingMigrations());
    }

    [Fact]
    public async Task ResponseTimeColumn_IsGone_AndTheRecordsStay()
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LearningEngineDbContext>();
        var owner = $"alice-{Guid.NewGuid():N}";
        MigrateTo(db, "_ResponseTimeUnused");
        Assert.Equal(1, ResponseTimeColumns(db));
        InsertAsBefore(db, owner, responseTimeMs: 0);

        db.Database.Migrate();

        Assert.Equal(0, ResponseTimeColumns(db));
        await service.AddRecordAsync(owner);
        Assert.Equal(2, db.LearningRecords.IgnoreQueryFilters().Count(record => record.OwnerId == owner));
    }

    private static int ResponseTimeColumns(LearningEngineDbContext db) =>
        db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS Value FROM information_schema.COLUMNS
            WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'LearningRecords' AND COLUMN_NAME = 'ResponseTimeMs'
            """).AsEnumerable().Single();

    private static void MigrateTo(LearningEngineDbContext db, string name) =>
        db.GetService<IMigrator>().Migrate(db.Database.GetMigrations().Single(migration => migration.EndsWith(name, StringComparison.Ordinal)));

    private static void InsertAsBefore(LearningEngineDbContext db, string owner, int responseTimeMs) =>
        db.Database.ExecuteSql($"""
            INSERT INTO LearningRecords (AnswerId, OwnerId, TopicId, ItemId, Correct, ResponseTimeMs, Source, AnsweredAt)
            VALUES (UUID(), {owner}, UUID(), UUID(), 1, {responseTimeMs}, 0, UTC_TIMESTAMP(6))
            """);

    private static List<int> ResponseTimes(LearningEngineDbContext db, string owner) =>
        [.. db.Database.SqlQuery<int>($"SELECT ResponseTimeMs AS Value FROM LearningRecords WHERE OwnerId = {owner}").AsEnumerable().Order()];

    [Fact]
    public void Migrate_RunAgain_ChangesNothing()
    {
        using var scope = service.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<LearningEngineDbContext>().Database;
        var applied = database.GetAppliedMigrations().ToList();

        database.Migrate();

        Assert.Equal(applied, database.GetAppliedMigrations());
        Assert.Empty(database.GetPendingMigrations());
    }
}