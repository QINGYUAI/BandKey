using System.Security.Cryptography;
using System.Text;

namespace BandKeyService;

public sealed record PendingPair(
    string Pin,
    string DeviceName,
    string PublicKey,
    string? InstallId,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    string SourceKey);

public sealed record PairingInfo(string DeviceName, string Pin, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);

public sealed record PairingStartResult(string? PairingId, string? Pin, string Error)
{
    public bool Ok => !string.IsNullOrEmpty(PairingId)
                      && !string.IsNullOrEmpty(Pin)
                      && string.IsNullOrEmpty(Error);
}

public sealed record PairingWindowResult(DateTimeOffset? ExpiresAt, string Error)
{
    public bool Ok => ExpiresAt is not null && string.IsNullOrEmpty(Error);
}

public sealed class PairingManager
{
    private static readonly TimeSpan PinLifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan PairingWindowLifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RequestRateWindow = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan FailureWindow = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan FailureCooldown = TimeSpan.FromMinutes(15);

    private const int MaxPinAttempts = 5;
    private const int MaxGlobalPinFailures = 10;
    private const int MaxPendingPairings = 4;
    private const int MaxRequestsPerSource = 5;
    private const int MaxGlobalRequests = 20;
    private const int MaxDeviceNameLength = 64;
    private const int MaxPublicKeyLength = 4096;
    private const int MaxInstallIdLength = 64;
    private const int MaxSourceKeyLength = 128;

    private readonly string? _fixedPin;
    private readonly object _gate = new();
    private readonly Dictionary<string, PendingPair> _pending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _attempts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Queue<DateTimeOffset>> _requestTimesBySource =
        new(StringComparer.Ordinal);
    private readonly Queue<DateTimeOffset> _requestTimes = new();
    private readonly Queue<DateTimeOffset> _pinFailures = new();

    private DateTimeOffset _windowExpiresAt;
    private DateTimeOffset _blockedUntil;

    public PairingManager(string? fixedPin)
    {
        _fixedPin = string.IsNullOrWhiteSpace(fixedPin) ? null : fixedPin.Trim();
    }

    public PairingWindowResult OpenWindow()
    {
        var now = DateTimeOffset.UtcNow;
        lock (_gate)
        {
            PruneExpired(now);
            if (now < _blockedUntil)
            {
                return new PairingWindowResult(null, "pairing_locked");
            }

            _windowExpiresAt = now + PairingWindowLifetime;
            _pending.Clear();
            _attempts.Clear();
            return new PairingWindowResult(_windowExpiresAt, string.Empty);
        }
    }

    public void CloseWindow()
    {
        lock (_gate)
        {
            _windowExpiresAt = DateTimeOffset.MinValue;
            _pending.Clear();
            _attempts.Clear();
        }
    }

    public PairingStartResult StartPairing(
        string deviceName,
        string publicKey,
        string? installId = null,
        string? sourceKey = null)
    {
        if (string.IsNullOrWhiteSpace(publicKey) || publicKey.Length > MaxPublicKeyLength)
        {
            throw new CryptographicException("公钥长度无效");
        }

        using var _ = CryptoUtil.ImportPublicKey(publicKey);

        var normalizedInstallId = NormalizeInstallId(installId);
        var normalizedSource = NormalizeSourceKey(sourceKey);
        var now = DateTimeOffset.UtcNow;

        lock (_gate)
        {
            PruneExpired(now);
            if (now >= _windowExpiresAt)
            {
                return new PairingStartResult(null, null, "pairing_closed");
            }

            if (now < _blockedUntil)
            {
                return new PairingStartResult(null, null, "pairing_locked");
            }

            if (!AllowRequest(now, normalizedSource))
            {
                return new PairingStartResult(null, null, "pairing_rate_limited");
            }

            var replaced = _pending
                .Where(pair => string.Equals(pair.Value.SourceKey, normalizedSource, StringComparison.Ordinal))
                .Select(pair => pair.Key)
                .ToArray();
            foreach (var existingId in replaced)
            {
                _pending.Remove(existingId);
                _attempts.Remove(existingId);
            }

            if (_pending.Count >= MaxPendingPairings)
            {
                return new PairingStartResult(null, null, "pairing_busy");
            }

            var pairingId = Guid.NewGuid().ToString("N");
            var pin = _fixedPin ?? RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
            var expiresAt = now + PinLifetime;
            if (expiresAt > _windowExpiresAt)
            {
                expiresAt = _windowExpiresAt;
            }

            _pending[pairingId] = new PendingPair(
                pin,
                NormalizeDeviceName(deviceName),
                publicKey,
                normalizedInstallId,
                now,
                expiresAt,
                normalizedSource);

            return new PairingStartResult(pairingId, pin, string.Empty);
        }
    }

    public PairingInfo? Current()
    {
        var now = DateTimeOffset.UtcNow;
        lock (_gate)
        {
            PruneExpired(now);
            var pair = _pending.Values.OrderByDescending(pairing => pairing.CreatedAt).FirstOrDefault();
            return pair is null
                ? null
                : new PairingInfo(pair.DeviceName, pair.Pin, pair.CreatedAt, pair.ExpiresAt);
        }
    }

    public (bool Ok, PendingPair? Pair, string Error) Confirm(string pairingId, string pin)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_gate)
        {
            PruneExpired(now);
            if (!_pending.TryGetValue(pairingId, out var pair))
            {
                return (false, null, "unknown_pairing");
            }

            if (now >= pair.ExpiresAt)
            {
                _pending.Remove(pairingId);
                _attempts.Remove(pairingId);
                return (false, null, "pairing_expired");
            }

            var normalizedPin = string.Concat(pin.Where(character => !char.IsWhiteSpace(character)));
            if (!PinMatches(pair.Pin, normalizedPin))
            {
                var attempts = _attempts.TryGetValue(pairingId, out var count) ? count + 1 : 1;
                _attempts[pairingId] = attempts;
                _pinFailures.Enqueue(now);
                PrunePinFailures(now);

                if (_pinFailures.Count >= MaxGlobalPinFailures)
                {
                    EnterFailureCooldown(now);
                    return (false, null, "pairing_locked");
                }

                if (attempts >= MaxPinAttempts)
                {
                    _pending.Remove(pairingId);
                    _attempts.Remove(pairingId);
                    return (false, null, "pairing_locked");
                }

                return (false, null, "wrong_pin");
            }

            if (!_pending.Remove(pairingId))
            {
                return (false, null, "unknown_pairing");
            }

            _attempts.Remove(pairingId);
            _pinFailures.Clear();
            return (true, pair, string.Empty);
        }
    }

    private bool AllowRequest(DateTimeOffset now, string sourceKey)
    {
        PruneRateLimits(now);
        if (_requestTimes.Count >= MaxGlobalRequests)
        {
            return false;
        }

        if (!_requestTimesBySource.TryGetValue(sourceKey, out var sourceTimes))
        {
            sourceTimes = new Queue<DateTimeOffset>();
            _requestTimesBySource[sourceKey] = sourceTimes;
        }

        if (sourceTimes.Count >= MaxRequestsPerSource)
        {
            return false;
        }

        _requestTimes.Enqueue(now);
        sourceTimes.Enqueue(now);
        return true;
    }

    private void PruneExpired(DateTimeOffset now)
    {
        PruneRateLimits(now);
        PrunePinFailures(now);

        if (now >= _windowExpiresAt)
        {
            _pending.Clear();
            _attempts.Clear();
            return;
        }

        foreach (var pair in _pending.Where(pair => now >= pair.Value.ExpiresAt).ToArray())
        {
            _pending.Remove(pair.Key);
            _attempts.Remove(pair.Key);
        }
    }

    private void PruneRateLimits(DateTimeOffset now)
    {
        var cutoff = now - RequestRateWindow;
        while (_requestTimes.Count > 0 && _requestTimes.Peek() < cutoff)
        {
            _requestTimes.Dequeue();
        }

        foreach (var source in _requestTimesBySource.ToArray())
        {
            while (source.Value.Count > 0 && source.Value.Peek() < cutoff)
            {
                source.Value.Dequeue();
            }

            if (source.Value.Count == 0)
            {
                _requestTimesBySource.Remove(source.Key);
            }
        }
    }

    private void PrunePinFailures(DateTimeOffset now)
    {
        var cutoff = now - FailureWindow;
        while (_pinFailures.Count > 0 && _pinFailures.Peek() < cutoff)
        {
            _pinFailures.Dequeue();
        }

        if (_blockedUntil > DateTimeOffset.MinValue && now >= _blockedUntil)
        {
            _blockedUntil = DateTimeOffset.MinValue;
        }
    }

    private void EnterFailureCooldown(DateTimeOffset now)
    {
        _blockedUntil = now + FailureCooldown;
        _pinFailures.Clear();
        _pending.Clear();
        _attempts.Clear();
    }

    private static string NormalizeDeviceName(string deviceName)
    {
        var normalized = (deviceName ?? "").Trim();
        if (normalized.Length == 0)
        {
            return "未命名设备";
        }

        return normalized.Length <= MaxDeviceNameLength
            ? normalized
            : normalized[..MaxDeviceNameLength];
    }

    private static string? NormalizeInstallId(string? installId)
    {
        var normalized = (installId ?? "").Trim();
        if (normalized.Length == 0)
        {
            return null;
        }

        if (normalized.Length > MaxInstallIdLength
            || normalized.Any(character =>
                !char.IsAsciiLetterOrDigit(character) && character is not '-' and not '_'))
        {
            throw new ArgumentException("安装实例 ID 无效");
        }

        return normalized;
    }

    private static string NormalizeSourceKey(string? sourceKey)
    {
        var normalized = (sourceKey ?? "").Trim();
        if (normalized.Length == 0)
        {
            return "unknown";
        }

        return normalized.Length <= MaxSourceKeyLength
            ? normalized
            : normalized[..MaxSourceKeyLength];
    }

    private static bool PinMatches(string expected, string actual)
    {
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var actualBytes = Encoding.UTF8.GetBytes(actual);
        return expectedBytes.Length == actualBytes.Length
               && CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
    }
}
