using System.Buffers;
using System.Buffers.Binary;
using System.Buffers.Text;

namespace DorkNet.Server.Services.Plex;

/// <summary>
/// A YouTube video's id: 11 characters of base64url, which are exactly a
/// 64-bit number. What a room shares about a video goes by that number, as it
/// does for Plex titles. Those are small numbers, so the two don't meet.
/// </summary>
public static class YouTubeId
{
    public const int Length = 11;

    /// <summary>Null when it isn't an id.</summary>
    public static long? Number(string? id)
    {
        Span<byte> bytes = stackalloc byte[sizeof(long)];
        return id is { Length: Length } && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
               // Refuses a last character with more than its four bits, where
               // TryDecodeFromChars would throw.
               && Base64Url.DecodeFromChars(id, bytes, out _, out var written) == OperationStatus.Done
               && written == sizeof(long)
            ? BinaryPrimitives.ReadInt64BigEndian(bytes) : null;
    }
}
