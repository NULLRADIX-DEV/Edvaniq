using Microsoft.EntityFrameworkCore;

using MySql.Data.MySqlClient;

namespace Edvaniq.BuildingBlocks.Infrastructure.Deletions;

// An event handler got to the same rows first, a second try finds what it left
internal static class LostRace
{
    private const int DuplicateKey = 1062;
    private const int Deadlock = 1213;

    // A locking read throws the deadlock as it is, a save wraps it
    public static bool Caused(Exception exception) =>
        exception is DbUpdateConcurrencyException
            or MySqlException { Number: Deadlock }
            or DbUpdateException { InnerException: MySqlException { Number: DuplicateKey or Deadlock } };
}