namespace Edvaniq.Services.Flashcards.Domain;

// MySQL cuts to microseconds, uncut the same time in memory would look newer.
internal static class Microseconds
{
    public static DateTime Of(DateTime value) => new(value.Ticks - (value.Ticks % 10), DateTimeKind.Utc);
}