using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BandKeyService;

public sealed class UsbKeyToken
{
    private const int MaxTokenBytes = 4096;
    private const int SecretBytes = 32;
    private const string TokenType = "bandkey-usb-key";

    private static readonly Regex s_keyIdPattern = new("^[0-9a-f]{32}$", RegexOptions.CultureInvariant);

    public string KeyId { get; }
    public byte[] Secret { get; }
    public string SecretHash { get; }

    private UsbKeyToken(string keyId, byte[] secret)
    {
        KeyId = keyId;
        Secret = secret;
        SecretHash = ComputeHash(secret);
    }

    public static bool TryRead(string path, out UsbKeyToken? token, out string error)
    {
        return TryRead(path, out token, out error, out _);
    }

    public static bool TryRead(string path, out UsbKeyToken? token, out string error, out bool transientIo)
    {
        token = null;
        transientIo = false;

        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            error = "token_missing";
            return false;
        }

        byte[] bytes;
        try
        {
            var fullPath = Path.GetFullPath(path);
            var parent = Directory.GetParent(fullPath);
            if (IsReparsePoint(File.GetAttributes(fullPath)) ||
                (parent is not null && IsReparsePoint(parent.Attributes)))
            {
                error = "reparse_point";
                return false;
            }

            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaxTokenBytes)
            {
                error = "token_too_large";
                return false;
            }

            bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = "read_error";
            transientIo = true;
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(bytes);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "token_invalid";
                return false;
            }

            var rootElement = document.RootElement;
            if (!rootElement.TryGetProperty("v", out var version) ||
                version.ValueKind != JsonValueKind.Number ||
                !version.TryGetInt32(out var versionNumber) ||
                versionNumber != 1)
            {
                error = "token_invalid";
                return false;
            }

            if (!rootElement.TryGetProperty("type", out var type) ||
                type.ValueKind != JsonValueKind.String ||
                type.GetString() != TokenType)
            {
                error = "token_invalid";
                return false;
            }

            if (!rootElement.TryGetProperty("keyId", out var keyIdElement) ||
                keyIdElement.ValueKind != JsonValueKind.String)
            {
                error = "token_invalid";
                return false;
            }

            var keyId = keyIdElement.GetString()!;
            if (keyId.Length != 32 || !s_keyIdPattern.IsMatch(keyId))
            {
                error = "token_invalid";
                return false;
            }

            if (!rootElement.TryGetProperty("secret", out var secretElement) ||
                secretElement.ValueKind != JsonValueKind.String ||
                !TryDecodeBase64Url(secretElement.GetString()!, out var secret) ||
                secret.Length != SecretBytes)
            {
                error = "token_invalid";
                return false;
            }

            token = new UsbKeyToken(keyId, secret);
            error = string.Empty;
            return true;
        }
        catch (JsonException)
        {
            error = "token_invalid";
            return false;
        }
    }

    public static string ComputeHash(byte[] secret)
    {
        return Convert.ToHexStringLower(SHA256.HashData(secret));
    }

    public static bool HashEquals(string expectedHex, string actualHex)
    {
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expectedHex),
            Encoding.ASCII.GetBytes(actualHex));
    }

    private static bool TryDecodeBase64Url(string value, out byte[] bytes)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        switch (padded.Length % 4)
        {
            case 2:
                padded += "==";
                break;
            case 3:
                padded += "=";
                break;
            case 1:
                bytes = Array.Empty<byte>();
                return false;
        }

        try
        {
            bytes = Convert.FromBase64String(padded);
            return true;
        }
        catch (FormatException)
        {
            bytes = Array.Empty<byte>();
            return false;
        }
    }

    private static bool IsReparsePoint(FileAttributes attributes)
    {
        return (attributes & FileAttributes.ReparsePoint) != 0;
    }
}
