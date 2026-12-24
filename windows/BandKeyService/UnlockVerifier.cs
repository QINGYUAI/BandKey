using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace BandKeyService;

public sealed class UnlockVerifier
{
    private static readonly TimeSpan MaxSkew = TimeSpan.FromSeconds(120);
    private const long NonceTtlSeconds = 300;
    private const int MaxPersistedNonces = 4096;

    private readonly DeviceStore _store;
    private readonly string? _nonceFilePath;
    private readonly Dictionary<string, long> _nonces;
    private readonly object _gate = new();

    public UnlockVerifier(DeviceStore store, string? nonceFilePath = null)
    {
        _store = store;
        _nonceFilePath = string.IsNullOrWhiteSpace(nonceFilePath) ? null : nonceFilePath;
        _nonces = LoadNonces(_nonceFilePath);
    }

    public (bool Ok, string Error) Verify(UnlockRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.DeviceId))
        {
            return (false, "missing_device_id");
        }

        var device = _store.Find(request.DeviceId);
        if (device is null)
        {
            return (false, "unknown_device");
        }

        var now = DateTimeOffset.UtcNow;
        DateTimeOffset timestamp;
        try
        {
            timestamp = DateTimeOffset.FromUnixTimeSeconds(request.Timestamp);
        }
        catch (ArgumentOutOfRangeException)
        {
            return (false, "timestamp_out_of_range");
        }

        if (Math.Abs((now - timestamp).TotalSeconds) > MaxSkew.TotalSeconds)
        {
            return (false, "timestamp_out_of_range");
        }

        if (string.IsNullOrWhiteSpace(request.Nonce) || request.Nonce.Length is < 8 or > 128)
        {
            return (false, "invalid_nonce");
        }

        var data = $"unlock:{request.DeviceId}:{request.Nonce}:{request.Timestamp}";
        if (string.IsNullOrWhiteSpace(request.Signature))
        {
            return (false, "bad_signature");
        }

        try
        {
            if (!CryptoUtil.VerifySignature(device.PublicKey, data, request.Signature))
            {
                return (false, "bad_signature");
            }
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or ArgumentException)
        {
            return (false, "bad_signature");
        }

        var nowSeconds = now.ToUnixTimeSeconds();
        lock (_gate)
        {
            if (_nonces.ContainsKey(request.Nonce))
            {
                return (false, "replayed_nonce");
            }

            _nonces[request.Nonce] = nowSeconds;
            PruneNoncesLocked(nowSeconds);
            TrimOldest(_nonces);
            Persist();
        }

        return (true, string.Empty);
    }

    public (bool Ok, string Error) VerifyRevocation(DeviceRevokeRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.DeviceId))
        {
            return (false, "missing_device_id");
        }

        var device = _store.Find(request.DeviceId.Trim());
        if (device is null)
        {
            return (false, "unknown_device");
        }

        if (string.IsNullOrWhiteSpace(request.Nonce) || request.Nonce.Length is < 8 or > 128)
        {
            return (false, "invalid_nonce");
        }

        if (string.IsNullOrWhiteSpace(request.Signature))
        {
            return (false, "bad_signature");
        }

        var data = $"revoke:{device.DeviceId}:{request.Nonce}";
        try
        {
            if (!CryptoUtil.VerifySignature(device.PublicKey, data, request.Signature))
            {
                return (false, "bad_signature");
            }
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or ArgumentException)
        {
            return (false, "bad_signature");
        }

        return (true, string.Empty);
    }

    private static Dictionary<string, long> LoadNonces(string? path)
    {
        var nonces = new Dictionary<string, long>(StringComparer.Ordinal);
        if (path is null || !File.Exists(path))
        {
            return nonces;
        }

        try
        {
            var json = File.ReadAllText(path);
            var loaded = JsonSerializer.Deserialize<Dictionary<string, long>>(json);
            if (loaded is null)
            {
                ServiceLog.Write($"[verifier] nonce 缓存文件为空，已按空缓存启动: {path}");
                return nonces;
            }

            var nowSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            foreach (var kv in loaded)
            {
                if (nowSeconds - kv.Value <= NonceTtlSeconds)
                {
                    nonces[kv.Key] = kv.Value;
                }
            }

            TrimOldest(nonces);
        }
        catch (Exception ex)
        {
            ServiceLog.Write($"[verifier] 读取 nonce 缓存失败，已按空缓存启动: {ex.Message}");
            nonces.Clear();
        }

        return nonces;
    }

    private void PruneNoncesLocked(long nowSeconds)
    {
        var expired = _nonces
            .Where(kv => nowSeconds - kv.Value > NonceTtlSeconds)
            .Select(kv => kv.Key)
            .ToList();
        foreach (var key in expired)
        {
            _nonces.Remove(key);
        }
    }

    private static void TrimOldest(Dictionary<string, long> nonces)
    {
        var excess = nonces.Count - MaxPersistedNonces;
        if (excess <= 0)
        {
            return;
        }

        foreach (var key in nonces
                     .OrderBy(kv => kv.Value)
                     .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                     .Take(excess)
                     .Select(kv => kv.Key)
                     .ToArray())
        {
            nonces.Remove(key);
        }
    }

    private void Persist()
    {
        var path = _nonceFilePath;
        if (path is null)
        {
            return;
        }

        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempPath = path + ".tmp";
            var json = JsonSerializer.Serialize(_nonces);
            File.WriteAllText(tempPath, json, new UTF8Encoding(false));
            File.Move(tempPath, path, overwrite: true);
        }
        catch (Exception ex)
        {
            ServiceLog.Write($"[verifier] 写入 nonce 缓存失败: {ex.Message}");
        }
    }
}
