using System.Buffers.Binary;
using System.Security.Cryptography;

namespace DorkNet.Server.Services;

public static class RoomCodeService
{
    private const string Alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";

    public static string Normalize(string? code)
        => (code ?? string.Empty).Trim().Replace("-", string.Empty).ToUpperInvariant();

    /// <summary>The same code after a restart and on every server, which
    /// <see cref="HashCode"/> doesn't promise.</summary>
    public static string Generate(long instanceId)
    {
        Span<byte> id = stackalloc byte[8], hash = stackalloc byte[SHA256.HashSizeInBytes];
        BinaryPrimitives.WriteInt64LittleEndian(id, instanceId);
        SHA256.HashData(id, hash);
        var value = BinaryPrimitives.ReadUInt64LittleEndian(hash);
        Span<char> chars = stackalloc char[6];
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = Alphabet[(int)(value % (uint)Alphabet.Length)];
            value /= (uint)Alphabet.Length;
        }
        return new string(chars);
    }
}
