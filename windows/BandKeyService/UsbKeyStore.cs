using System.Text.Json;

namespace BandKeyService;

public sealed record UsbKeyRecord(
    string KeyId,
    string Name,
    string VolumeLabel,
    string SecretSha256,
    string VolumeGuid,
    string VolumeSerial,
    string? DiskSerial,
    bool DiskSerialBound,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastUsedAt);

public sealed class UsbKeyStore
{
    private const int MaxKeys = 16;
    private const string LimitReached = "limit_reached";

    private readonly string _path;
    private readonly string _backupPath;
    private readonly object _gate = new();
    private List<UsbKeyRecord> _keys = new();

    public UsbKeyStore(string path)
    {
        _path = path;
        _backupPath = path + ".bak";
    }

    public int Count
    {
        get { lock (_gate) { return _keys.Count; } }
    }

    public IReadOnlyList<UsbKeyRecord> Keys
    {
        get { lock (_gate) { return _keys.ToList(); } }
    }

    public void Load()
    {
        lock (_gate)
        {
            if (TryLoad(_path, out var keys))
            {
                _keys = keys;
                return;
            }

            if (TryLoad(_backupPath, out keys))
            {
                _keys = keys;
                try
                {
                    // 修复主文件时不能覆盖刚用于恢复的好备份：损坏的主文件不能
                    // 被 File.Replace 移入 .bak，否则主备会同时损坏。
                    Save(_keys, createBackup: false);
                }
                catch (Exception ex)
                {
                    ServiceLog.Write($"[store] 钥匙库备份恢复成功，但主文件修复失败: {ex.Message}");
                }
                return;
            }

            if (File.Exists(_path))
            {
                ServiceLog.Write($"[store] 钥匙库和备份均不可读，已使用空钥匙库: {_path}");
            }

            _keys = new List<UsbKeyRecord>();
        }
    }

    public UsbKeyRecord? FindByKeyId(string keyId)
    {
        lock (_gate)
        {
            return _keys.FirstOrDefault(k => string.Equals(k.KeyId, keyId, StringComparison.Ordinal));
        }
    }

    public UsbKeyRecord? FindByVolume(string volumeGuid)
    {
        lock (_gate)
        {
            return _keys.FirstOrDefault(k => string.Equals(k.VolumeGuid, volumeGuid, StringComparison.OrdinalIgnoreCase));
        }
    }

    public void AddOrReplace(UsbKeyRecord record, out bool replaced)
    {
        lock (_gate)
        {
            var normalized = record with
            {
                VolumeSerial = (record.VolumeSerial ?? "").Trim().ToUpperInvariant()
            };

            var next = _keys.ToList();
            var existingIndex = next.FindIndex(k => string.Equals(
                k.VolumeGuid,
                normalized.VolumeGuid,
                StringComparison.OrdinalIgnoreCase));
            if (existingIndex >= 0)
            {
                next[existingIndex] = normalized;
                replaced = true;
            }
            else
            {
                if (next.Count >= MaxKeys)
                {
                    throw new InvalidOperationException(LimitReached);
                }

                next.Add(normalized);
                replaced = false;
            }

            Save(next);
            _keys = next;
        }
    }

    public bool Remove(string keyId)
    {
        lock (_gate)
        {
            var next = _keys.Where(k => !string.Equals(k.KeyId, keyId, StringComparison.Ordinal)).ToList();
            if (next.Count == _keys.Count)
            {
                return false;
            }

            Save(next);
            _keys = next;
            return true;
        }
    }

    public void Touch(string keyId, DateTimeOffset at)
    {
        lock (_gate)
        {
            var index = _keys.FindIndex(k => string.Equals(k.KeyId, keyId, StringComparison.Ordinal));
            if (index < 0)
            {
                return;
            }

            var next = _keys.ToList();
            next[index] = next[index] with { LastUsedAt = at };
            Save(next);
            _keys = next;
        }
    }

    private void Save(IReadOnlyList<UsbKeyRecord> keys, bool createBackup = true)
    {
        var dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempPath = _path + ".tmp";
        var json = JsonSerializer.SerializeToUtf8Bytes(new UsbKeyFile(1, keys.ToList()), JsonOpts);
        try
        {
            using (var stream = new FileStream(
                       tempPath,
                       FileMode.Create,
                       FileAccess.Write,
                       FileShare.None,
                       4096,
                       FileOptions.WriteThrough))
            {
                stream.Write(json);
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(_path))
            {
                if (createBackup)
                {
                    File.Replace(tempPath, _path, _backupPath, ignoreMetadataErrors: true);
                }
                else
                {
                    // 备份恢复路径：直接覆盖损坏的主文件，保留原有 .bak 不动。
                    File.Move(tempPath, _path, overwrite: true);
                }
            }
            else
            {
                File.Move(tempPath, _path);
            }
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // 临时文件清理失败不影响已成功的原子替换
            }
        }
    }

    private bool TryLoad(string path, out List<UsbKeyRecord> keys)
    {
        keys = new List<UsbKeyRecord>();
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            var json = File.ReadAllText(path);
            var file = JsonSerializer.Deserialize<UsbKeyFile>(json, JsonOpts);
            keys = Normalize(file?.Keys);
            return true;
        }
        catch (Exception ex)
        {
            ServiceLog.Write($"[store] 钥匙库读取失败 {path}: {ex.Message}");
            return false;
        }
    }

    private static List<UsbKeyRecord> Normalize(IEnumerable<UsbKeyRecord?>? keys)
    {
        var result = new List<UsbKeyRecord>();
        if (keys is null)
        {
            return result;
        }

        foreach (var key in keys)
        {
            if (key is null
                || string.IsNullOrWhiteSpace(key.KeyId)
                || string.IsNullOrWhiteSpace(key.VolumeGuid))
            {
                continue;
            }

            result.Add(key with
            {
                KeyId = key.KeyId.Trim(),
                VolumeGuid = key.VolumeGuid.Trim(),
                VolumeSerial = (key.VolumeSerial ?? "").Trim().ToUpperInvariant()
            });
        }

        return result;
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private sealed record UsbKeyFile(int Version, List<UsbKeyRecord> Keys);
}
