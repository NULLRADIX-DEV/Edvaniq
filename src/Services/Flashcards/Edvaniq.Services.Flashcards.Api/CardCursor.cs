using System.Buffers.Binary;
using System.Buffers.Text;

using Edvaniq.Services.Flashcards.Application;

namespace Edvaniq.Services.Flashcards.Api;

// Opaque to the client, it only hands it back.
internal static class CardCursor
{
    private const int TicksLength = sizeof(long);
    private const int Length = TicksLength + 16;

    public static string Write(CardPosition position)
    {
        Span<byte> bytes = stackalloc byte[Length];
        BinaryPrimitives.WriteInt64BigEndian(bytes, position.CreatedAt.Ticks);
        position.Id.TryWriteBytes(bytes[TicksLength..]);
        return Base64Url.EncodeToString(bytes);
    }

    public static bool TryRead(string cursor, out CardPosition position)
    {
        position = default;
        if (!Base64Url.IsValid(cursor, out var length) || length != Length)
        {
            return false;
        }

        var bytes = Base64Url.DecodeFromChars(cursor);
        var ticks = BinaryPrimitives.ReadInt64BigEndian(bytes);
        if (ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks)
        {
            return false;
        }

        position = new CardPosition(new DateTime(ticks, DateTimeKind.Utc), new Guid(bytes.AsSpan(TicksLength)));
        return true;
    }
}