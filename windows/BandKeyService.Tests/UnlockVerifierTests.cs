using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BandKeyService;
using Xunit;

namespace BandKeyService.Tests;

public sealed class UnlockVerifierTests : IDisposable
{
    private readonly string _tempDir;
    private readonly DeviceStore _store;
    private readonly ECDsa _key;
    private readonly Device _device;

    public UnlockVerifierTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "bandkey-verifier-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _store = new DeviceStore(Path.Combine(_tempDir, "devices.json"));
        _store.Load();
        _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicKey = Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo());
        _device = _store.Add("测试设备", publicKey, "install-test");
    }

    public void Dispose()
    {
        _key.Dispose();
        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // 临时目录清理失败不影响测试结果
        }
    }

    private UnlockRequest CreateRequest(
        long? timestamp = null,
        string? nonce = null,
        string? deviceId = null,
        bool badSignature = false)
    {
        var id = deviceId ?? _device.DeviceId;
        var n = nonce ?? Guid.NewGuid().ToString("N");
        var ts = timestamp ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var data = $"unlock:{id}:{n}:{ts}";
        string signature;
        if (badSignature)
        {
            using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            signature = Convert.ToBase64String(
                other.SignData(Encoding.UTF8.GetBytes(data), HashAlgorithmName.SHA256));
        }
        else
        {
            signature = Convert.ToBase64String(
                _key.SignData(Encoding.UTF8.GetBytes(data), HashAlgorithmName.SHA256));
        }

        return new UnlockRequest(id, n, ts, signature, null, null);
    }

    [Fact]
    public void ValidRequestAccepted()
    {
        var verifier = new UnlockVerifier(_store);

        var (ok, error) = verifier.Verify(CreateRequest());

        Assert.True(ok);
        Assert.Equal(string.Empty, error);
    }

    [Fact]
    public void UnknownDeviceRejected()
    {
        var verifier = new UnlockVerifier(_store);

        var (ok, error) = verifier.Verify(CreateRequest(deviceId: "unknown-device-id"));

        Assert.False(ok);
        Assert.Equal("unknown_device", error);
    }

    [Fact]
    public void BadSignatureRejected()
    {
        var verifier = new UnlockVerifier(_store);

        var (ok, error) = verifier.Verify(CreateRequest(badSignature: true));

        Assert.False(ok);
        Assert.Equal("bad_signature", error);
    }

    [Theory]
    [InlineData(-121)]
    [InlineData(121)]
    public void TimestampOutsideWindowRejected(int offsetSeconds)
    {
        var verifier = new UnlockVerifier(_store);
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + offsetSeconds;

        var (ok, error) = verifier.Verify(CreateRequest(timestamp: timestamp));

        Assert.False(ok);
        Assert.Equal("timestamp_out_of_range", error);
    }

    [Fact]
    public void ReplayedNonceRejected()
    {
        var verifier = new UnlockVerifier(_store);
        var request = CreateRequest();

        var first = verifier.Verify(request);
        var second = verifier.Verify(request);

        Assert.True(first.Ok);
        Assert.False(second.Ok);
        Assert.Equal("replayed_nonce", second.Error);
    }

    [Fact]
    public void PersistedNonceRejectsAfterRestart()
    {
        var noncePath = Path.Combine(_tempDir, "nonces.json");
        var first = new UnlockVerifier(_store, noncePath);
        var request = CreateRequest();

        var accepted = first.Verify(request);
        var restarted = new UnlockVerifier(_store, noncePath);
        var replayed = restarted.Verify(request);

        Assert.True(accepted.Ok);
        Assert.True(File.Exists(noncePath));
        Assert.False(replayed.Ok);
        Assert.Equal("replayed_nonce", replayed.Error);
    }

    [Fact]
    public void ExpiredNoncePrunedOnLoad()
    {
        var noncePath = Path.Combine(_tempDir, "nonces.json");
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var seeded = new Dictionary<string, long>
        {
            ["oldnonce"] = now - 301,
            ["keptnonce1234"] = now
        };
        File.WriteAllText(noncePath, JsonSerializer.Serialize(seeded));
        var verifier = new UnlockVerifier(_store, noncePath);

        var expiredReplay = verifier.Verify(CreateRequest(nonce: "oldnonce"));
        var keptReplay = verifier.Verify(CreateRequest(nonce: "keptnonce1234"));

        Assert.True(expiredReplay.Ok);
        Assert.Equal(string.Empty, expiredReplay.Error);
        Assert.False(keptReplay.Ok);
        Assert.Equal("replayed_nonce", keptReplay.Error);
    }

    [Fact]
    public void CorruptNonceFileStartsEmpty()
    {
        var noncePath = Path.Combine(_tempDir, "nonces.json");
        File.WriteAllText(noncePath, "not json {{{");
        var verifier = new UnlockVerifier(_store, noncePath);

        var (ok, error) = verifier.Verify(CreateRequest());

        Assert.True(ok);
        Assert.Equal(string.Empty, error);
    }
}
