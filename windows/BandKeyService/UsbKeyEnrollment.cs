using System.ComponentModel;

namespace BandKeyService;

public enum UsbProbeStatus
{
    Matched,
    Ignored,
    Transient
}

public sealed record UsbKeyProbeResult(UsbProbeStatus Status, UsbKeyRecord? Key, string Reason)
{
    public static UsbKeyProbeResult Matched(UsbKeyRecord key)
        => new(UsbProbeStatus.Matched, key, "matched");

    public static UsbKeyProbeResult Ignored(string reason)
        => new(UsbProbeStatus.Ignored, null, reason);

    public static UsbKeyProbeResult Transient(string reason)
        => new(UsbProbeStatus.Transient, null, reason);
}

public interface IUsbKeyProbe
{
    UsbKeyProbeResult Probe(UsbVolume volume);
}

public sealed record UsbKeyCheckResult(
    bool Ok,
    bool Bound,
    string? KeyId,
    string? Name,
    bool HasTokenFile,
    string? DriveLetter,
    string? VolumeLabel,
    string? Error);

public sealed record UsbKeyRegisterResult(UsbKeyRecord? Key, string? Error);

/// <summary>
/// 绑定与插入探测：托盘通过 Check/Register 管理 U 盘钥匙，
/// watcher 通过 Probe 判断当前卷是否为已绑定的钥匙。
/// </summary>
public sealed class UsbKeyEnrollment : IUsbKeyProbe
{
    private const string TokenDirectoryName = "BandKey";
    private const string TokenFileName = "usb-key.json";
    private const string DefaultName = "U 盘钥匙";
    private const int MaxNameLength = 64;
    private const string NotRemovable = "not_removable";
    private const string TokenMissing = "token_missing";
    private const string TokenInvalid = "token_invalid";
    private const string LimitReached = "limit_reached";
    private const string ReadError = "read_error";

    private readonly IUsbVolumeSource _volumes;
    private readonly UsbKeyStore _store;

    public UsbKeyEnrollment(IUsbVolumeSource volumes, UsbKeyStore store)
    {
        _volumes = volumes ?? throw new ArgumentNullException(nameof(volumes));
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    public UsbKeyCheckResult Check(string driveRoot)
    {
        var volume = _volumes.FindByRoot(driveRoot);
        if (volume is null)
        {
            return CheckError(NotRemovable);
        }

        var hasTokenFile = File.Exists(GetTokenPath(volume.RootPath));

        UsbVolumeDetails details;
        try
        {
            details = _volumes.Describe(volume);
        }
        catch (Exception ex) when (IsTransientIo(ex))
        {
            return CheckError(ReadError);
        }

        var record = _store.FindByVolume(volume.VolumeGuid);
        return new UsbKeyCheckResult(
            Ok: true,
            Bound: record is not null,
            KeyId: record?.KeyId,
            Name: record?.Name,
            HasTokenFile: hasTokenFile,
            DriveLetter: volume.RootPath.TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar),
            VolumeLabel: details.VolumeLabel,
            Error: null);
    }

    public UsbKeyRegisterResult Register(string driveRoot, string name)
    {
        var volume = _volumes.FindByRoot(driveRoot);
        if (volume is null)
        {
            return new UsbKeyRegisterResult(null, NotRemovable);
        }

        if (!UsbKeyToken.TryRead(
                GetTokenPath(volume.RootPath),
                out var token,
                out var tokenError,
                out var transientIo))
        {
            return new UsbKeyRegisterResult(
                null,
                transientIo
                    ? ReadError
                    : (tokenError == TokenMissing ? TokenMissing : TokenInvalid));
        }

        UsbVolumeDetails details;
        try
        {
            details = _volumes.Describe(volume);
        }
        catch (Exception ex) when (IsTransientIo(ex))
        {
            return new UsbKeyRegisterResult(null, ReadError);
        }

        var diskSerialBound = UsbVolumeIdentity.IsUsableDiskSerial(details.DiskSerial);
        var record = new UsbKeyRecord(
            token!.KeyId,
            ResolveName(name, details.VolumeLabel),
            details.VolumeLabel,
            token.SecretHash,
            volume.VolumeGuid,
            details.VolumeSerial.ToString("X8"),
            diskSerialBound ? UsbVolumeIdentity.NormalizeDiskSerial(details.DiskSerial) : null,
            diskSerialBound,
            DateTimeOffset.UtcNow,
            null);

        try
        {
            _store.AddOrReplace(record, out _);
        }
        catch (InvalidOperationException ex) when (ex.Message == LimitReached)
        {
            return new UsbKeyRegisterResult(null, LimitReached);
        }
        catch (Exception ex) when (IsTransientIo(ex))
        {
            return new UsbKeyRegisterResult(null, ReadError);
        }

        return new UsbKeyRegisterResult(record, null);
    }

    public UsbKeyProbeResult Probe(UsbVolume volume)
    {
        try
        {
            var details = _volumes.Describe(volume);
            if (!UsbKeyToken.TryRead(
                    GetTokenPath(volume.RootPath),
                    out var token,
                    out var tokenError,
                    out var transientIo))
            {
                return transientIo
                    ? UsbKeyProbeResult.Transient(ReadError)
                    : UsbKeyProbeResult.Ignored(tokenError);
            }

            var record = _store.FindByKeyId(token!.KeyId);
            if (record is null)
            {
                return UsbKeyProbeResult.Ignored("unknown_key");
            }

            if (string.IsNullOrEmpty(record.SecretSha256) ||
                !UsbKeyToken.HashEquals(record.SecretSha256, token.SecretHash))
            {
                return UsbKeyProbeResult.Ignored("secret_mismatch");
            }

            if (!string.Equals(record.VolumeGuid, volume.VolumeGuid, StringComparison.OrdinalIgnoreCase))
            {
                return UsbKeyProbeResult.Ignored("volume_mismatch");
            }

            var volumeSerial = details.VolumeSerial.ToString("X8");
            if (!string.Equals(record.VolumeSerial, volumeSerial, StringComparison.OrdinalIgnoreCase))
            {
                return UsbKeyProbeResult.Ignored("volume_mismatch");
            }

            if (record.DiskSerialBound &&
                !string.Equals(
                    record.DiskSerial,
                    UsbVolumeIdentity.NormalizeDiskSerial(details.DiskSerial),
                    StringComparison.Ordinal))
            {
                return UsbKeyProbeResult.Ignored("disk_mismatch");
            }

            return UsbKeyProbeResult.Matched(record);
        }
        catch (Exception ex) when (IsTransientIo(ex))
        {
            return UsbKeyProbeResult.Transient(ReadError);
        }
    }

    private static UsbKeyCheckResult CheckError(string error)
        => new(false, false, null, null, false, null, null, error);

    private static bool IsTransientIo(Exception ex)
        => ex is IOException or UnauthorizedAccessException or Win32Exception;

    private static string GetTokenPath(string driveRoot)
    {
        var fullPath = Path.GetFullPath(driveRoot);
        var root = Path.EndsInDirectorySeparator(fullPath)
            ? fullPath
            : fullPath + Path.DirectorySeparatorChar;
        return Path.Combine(root, TokenDirectoryName, TokenFileName);
    }

    private static string ResolveName(string? name, string? volumeLabel)
    {
        var resolved = (name ?? string.Empty).Trim();
        if (resolved.Length == 0)
        {
            resolved = (volumeLabel ?? string.Empty).Trim();
        }

        if (resolved.Length == 0)
        {
            resolved = DefaultName;
        }

        return resolved.Length > MaxNameLength
            ? resolved[..MaxNameLength].TrimEnd()
            : resolved;
    }
}
