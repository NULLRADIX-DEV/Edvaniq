using Edvaniq.Services.Content.Infrastructure;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.Services.Content.IntegrationTests;

// #1236: the table outlives the model by one release, only the version before writes to it
internal static class OldCards
{
    // The same row the version before stored
    public static int Add(ContentDbContext db, string user, Guid document) =>
        db.Database.ExecuteSql($"""
            INSERT INTO Cards (Id, OwnerId, DocumentId, SectionId, TopicId, ModelId, PromptVersion, Front, Back, CreatedAt, SentAt)
            VALUES (UUID(), {user}, {document.ToString()}, UUID(), UUID(), 'Simulated', 'questions-9', 'Was spaltet Licht?', 'Wasser.', UTC_TIMESTAMP(6), UTC_TIMESTAMP(6))
            """);

    public static long Count(ContentDbContext db, Guid document) =>
        db.Database.SqlQuery<long>($"SELECT COUNT(*) AS Value FROM Cards WHERE DocumentId = {document.ToString()}").Single();
}