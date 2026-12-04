using System.Security.Cryptography;
using System.Text;

namespace BandKeyService;

public sealed class ServerIdentity : IDisposable
{
    private const int MaxIdentityFileBytes = 16 * 1024;
    private const string IdentityFileName = "server-identity.dat";

    private static ReadOnlySpan<byte> Magic => "BKSID01"u8;

    private readonly ECDsa _key;
    private readonly object _gate = new();

    private ServerIdentity(ECDsa key)
    {
        _key = key;
        PublicKey = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        Fingerprint = CreateFingerprint(key.ExportSubjectPublicKeyInfo());
    }

    public string PublicKey { get; }

    public string Fingerprint { get; }

    public static ServerIdentity LoadOrCreate(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        Directory.CreateDirectory(directory);

        var path = Path.Combine(directory, IdentityFileName);
        if (File.Exists(path))
        {
            return Load(path);
        }

        var generated = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var privateKey = generated.ExportPkcs8PrivateKey();
        byte[]? plaintext = null;
        byte[]? protectedBytes = null;
        try
        {
            plaintext = new byte[Magic.Length + privateKey.Length];
            Magic.CopyTo(plaintext);
            privateKey.CopyTo(plaintext, Magic.Length);
            protectedBytes = Dpapi.Protect(plaintext);
            WriteBytesAtomically(path, protectedBytes);
            return new ServerIdentity(generated);
        }
        catch
        {
            generated.Dispose();
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(privateKey);
            if (plaintext is not null)
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }
        }
    }

    public string Sign(string data)
    {
        lock (_gate)
        {
            var signature = _key.SignData(
                Encoding.UTF8.GetBytes(data),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.Rfc3279DerSequence);
            return Convert.ToBase64String(signature);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _key.Dispose();
        }
    }

    private static ServerIdentity Load(string path)
    {
        var protectedBytes = File.ReadAllBytes(path);
        if (protectedBytes.Length is <= 0 or > MaxIdentityFileBytes)
        {
            throw new CryptographicException("电脑身份密钥文件大小无效");
        }

        var plaintext = Dpapi.Unprotect(protectedBytes);
        try
        {
            if (plaintext.Length <= Magic.Length
                || !plaintext.AsSpan(0, Magic.Length).SequenceEqual(Magic))
            {
                throw new CryptographicException("电脑身份密钥文件格式无效");
            }

            var key = ECDsa.Create();
            try
            {
                key.ImportPkcs8PrivateKey(plaintext.AsSpan(Magic.Length), out _);
                var parameters = key.ExportParameters(includePrivateParameters: false);
                if (key.KeySize != 256
                    || !string.Equals(
                        parameters.Curve.Oid.Value,
                        ECCurve.NamedCurves.nistP256.Oid.Value,
                        StringComparison.Ordinal))
                {
                    throw new CryptographicException("电脑身份密钥必须使用 P-256");
                }

                return new ServerIdentity(key);
            }
            catch
            {
                key.Dispose();
                throw;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private static string CreateFingerprint(byte[] publicKey)
    {
        var hash = SHA256.HashData(publicKey);
        var shortHash = Convert.ToHexString(hash.AsSpan(0, 8));
        return string.Join(
            "-",
            Enumerable.Range(0, 4)
                .Select(index => shortHash.Substring(index * 4, 4)));
    }

    private static void WriteBytesAtomically(string path, byte[] contents)
    {
        var temp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(
                       temp,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None,
                       4096,
                       FileOptions.WriteThrough))
            {
                stream.Write(contents);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, path);
            temp = string.Empty;
        }
        finally
        {
            if (temp.Length > 0)
            {
                try
                {
                    File.Delete(temp);
                }
                catch
                {
                    // 临时文件清理失败不影响已经完成的原子创建。
                }
            }
        }
    }
}
