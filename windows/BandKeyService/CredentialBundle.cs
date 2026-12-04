using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace BandKeyService;

internal static class CredentialBundle
{
    private static ReadOnlySpan<byte> Magic => "BKCRED01"u8;
    private const int MaxUsernameBytes = 4096;
    private const int MaxPasswordBytes = 4096;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static byte[] Serialize(string username, string password)
    {
        var usernameBytes = StrictUtf8.GetBytes(username);
        var passwordBytes = Encoding.Unicode.GetBytes(password);
        try
        {
            if (usernameBytes.Length is 0 or > MaxUsernameBytes
                || passwordBytes.Length > MaxPasswordBytes
                || passwordBytes.Length == 0
                || passwordBytes.Length % sizeof(char) != 0)
            {
                throw new ArgumentException("凭据内容超出允许长度");
            }

            var result = new byte[Magic.Length + sizeof(ushort) + usernameBytes.Length
                                  + sizeof(uint) + passwordBytes.Length];
            var offset = 0;
            Magic.CopyTo(result);
            offset += Magic.Length;
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset), (ushort)usernameBytes.Length);
            offset += sizeof(ushort);
            usernameBytes.CopyTo(result, offset);
            offset += usernameBytes.Length;
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset), (uint)passwordBytes.Length);
            offset += sizeof(uint);
            passwordBytes.CopyTo(result, offset);
            return result;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
        }
    }

    public static bool TryReadUsername(ReadOnlySpan<byte> payload, out string username)
    {
        username = string.Empty;

        var offset = 0;
        if (payload.Length < Magic.Length + sizeof(ushort) + sizeof(uint)
            || !payload[..Magic.Length].SequenceEqual(Magic))
        {
            return false;
        }

        offset += Magic.Length;
        var usernameLength = BinaryPrimitives.ReadUInt16LittleEndian(
            payload.Slice(offset, sizeof(ushort)));
        offset += sizeof(ushort);
        if (usernameLength is 0 or > MaxUsernameBytes
            || payload.Length - offset < usernameLength + sizeof(uint))
        {
            return false;
        }

        var usernameBytes = payload.Slice(offset, usernameLength);
        offset += usernameLength;
        var passwordLength = BinaryPrimitives.ReadUInt32LittleEndian(
            payload.Slice(offset, sizeof(uint)));
        offset += sizeof(uint);
        if (passwordLength > MaxPasswordBytes
            || passwordLength % sizeof(char) != 0
            || payload.Length - offset != passwordLength)
        {
            return false;
        }

        try
        {
            var candidateUsername = StrictUtf8.GetString(usernameBytes);
            if (candidateUsername.Length == 0
                || candidateUsername.Contains('\0'))
            {
                return false;
            }

            username = candidateUsername;
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }
}
