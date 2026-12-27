using Microsoft.EntityFrameworkCore;

using MySql.Data.MySqlClient;

namespace Edvaniq.BuildingBlocks.Infrastructure.Deletions;

// An event handler got to the same rows first, a second try finds what it left
internal static class LostRace
{
    private const int DuplicateKey = 1062;
    private const int Deadlock = 1213;

    public static bool Caused(Exception exception) =>
        exception is DbUpdateConcurrencyException or DbUpdateException { InnerException: MySqlException { Number: DuplicateKey } }
        || IsDeadlock(exception);

    // A save wraps it and so does the driver between two rows, without the number
    private static bool IsDeadlock(Exception? exception) =>
        exception is not null && (exception is MySqlException { Number: Deadlock } || IsDeadlock(exception.InnerException));
}