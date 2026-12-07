using System.Security.Cryptography;
using System.Text;
using BandKeyService;

const string testKeyId = "0123456789abcdef0123456789abcdef";
var testSecret = Enumerable.Repeat((byte)0x01, 32).ToArray();
var expectedHash = Convert.ToHexStringLower(SHA256.HashData(testSecret));

var root = Path.Combine(Path.GetTempPath(), "bandkey-usbkey-probe-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var fileCounter = 0;
var storeCounter = 0;
var failures = 0;

Run("token-valid", () => {
    var path = WriteToken(ValidJson());
    Assert(UsbKeyToken.TryRead(path, out var token, out var error), error);
    Assert(token!.KeyId == testKeyId, "keyId");
    Assert(token.SecretHash == expectedHash, "hash");
    Assert(token.Secret.SequenceEqual(testSecret), "secret");
});

Run("token-too-large", () => {
    var path = WriteRaw(new byte[4097]);
    Assert(!UsbKeyToken.TryRead(path, out _, out var error) && error == "token_too_large", error);
});

Run("token-bad-version", () => {
    var path = WriteToken(ValidJson(version: 2));
    Assert(!UsbKeyToken.TryRead(path, out _, out var error) && error == "token_invalid", error);
});

Run("token-bad-keyid", () => {
    var upper = WriteToken(ValidJson(keyId: "0123456789ABCDEF0123456789ABCDEF"));
    Assert(!UsbKeyToken.TryRead(upper, out _, out var upperError) && upperError == "token_invalid", "uppercase: " + upperError);
    var shortId = WriteToken(ValidJson(keyId: "0123456789abcdef0123456789abcde"));
    Assert(!UsbKeyToken.TryRead(shortId, out _, out var shortError) && shortError == "token_invalid", "31 chars: " + shortError);
});

Run("token-bad-secret", () => {
    var path = WriteToken(ValidJson(secret: Enumerable.Repeat((byte)0x02, 31).ToArray()));
    Assert(!UsbKeyToken.TryRead(path, out _, out var error) && error == "token_invalid", error);
});

Run("token-malformed", () => {
    var path = WriteToken("{");
    Assert(!UsbKeyToken.TryRead(path, out _, out var error) && error == "token_invalid", error);
});

Run("token-missing", () => {
    var path = Path.Combine(root, "does-not-exist.json");
    Assert(!UsbKeyToken.TryRead(path, out _, out var error) && error == "token_missing", error);
});

Run("hash-fixed-time", () => {
    Assert(UsbKeyToken.HashEquals(expectedHash, expectedHash), "equal");
    Assert(!UsbKeyToken.HashEquals(expectedHash, new string('0', 64)), "different");
});

Run("disk-serial-usable", () => {
    Assert(UsbVolumeIdentity.IsUsableDiskSerial("ABC12345"), "valid");
    Assert(!UsbVolumeIdentity.IsUsableDiskSerial("00000000"), "all zero");
    Assert(!UsbVolumeIdentity.IsUsableDiskSerial("AAAAAAAA"), "all same");
    Assert(!UsbVolumeIdentity.IsUsableDiskSerial("   "), "whitespace");
    Assert(!UsbVolumeIdentity.IsUsableDiskSerial("N/A"), "N/A");
    Assert(!UsbVolumeIdentity.IsUsableDiskSerial("usb"), "usb");
    Assert(!UsbVolumeIdentity.IsUsableDiskSerial("abc"), "too short");
    Assert(!UsbVolumeIdentity.IsUsableDiskSerial(null), "null");
});

Run("disk-serial-normalize", () => {
    Assert(UsbVolumeIdentity.NormalizeDiskSerial("  ABC123\0 ") == "ABC123", "trim");
    Assert(UsbVolumeIdentity.NormalizeDiskSerial(null) == "", "null");
    Assert(UsbVolumeIdentity.NormalizeDiskSerial(new string('A', 80)) == new string('A', 64), "truncate");
});

Run("test-source-describe", () => {
    var testRoot = Path.Combine(root, "usb-test-root");
    Directory.CreateDirectory(testRoot);
    var source = new TestUsbVolumeSource(testRoot);
    var volumes = source.Enumerate();
    Assert(volumes.Count == 1, "count");
    var volume = volumes[0];
    Assert(volume.RootPath == Path.GetFullPath(testRoot) + "\\", "root path");
    Assert(volume.VolumeGuid == @"\\?\Volume{00000000-0000-0000-0000-000000000001}\", "guid");
    var found = source.FindByRoot(testRoot);
    Assert(found == volume, "find by root");
    Assert(source.FindByRoot(Path.Combine(root, "other-root")) is null, "find other");
    var details = source.Describe(volume);
    Assert(details.Volume == volume, "details volume");
    Assert(details.VolumeSerial == 0x12345678u, "serial");
    Assert(details.VolumeLabel == "BANDKEY-TEST", "label");
    Assert(details.DiskSerial == "TESTDISK0001", "disk serial");
});

Run("windows-source-smoke", () => {
    var source = new WindowsUsbVolumeSource();
    _ = source.Enumerate();
});

Run("store-add-reload", () => {
    var path = NewStorePath();
    var store = new UsbKeyStore(path);
    var record = MakeRecord(HexId(1), VolumeGuid(1), volumeSerial: "abcdef01");
    store.AddOrReplace(record, out var replaced);
    Assert(!replaced, "first add reported replace");
    Assert(store.Count == 1, "count");

    var json = File.ReadAllText(path);
    Assert(json.Contains("\"version\": 1"), "json version");
    Assert(json.Contains("\"keys\""), "json keys");
    Assert(json.Contains("\"keyId\""), "json keyId");
    Assert(!json.Contains("\"KeyId\""), "json not camelCase");
    Assert(json.Contains("\"volumeSerial\": \"ABCDEF01\""), "lowercase volume serial not persisted uppercase");

    var reloaded = new UsbKeyStore(path);
    reloaded.Load();
    Assert(reloaded.Count == 1, "reload count");
    var loaded = reloaded.FindByKeyId(record.KeyId);
    Assert(loaded is not null, "reload missing");
    Assert(loaded!.VolumeGuid == record.VolumeGuid, "volume guid");
    Assert(loaded.VolumeSerial == "ABCDEF01", "volume serial");
    Assert(loaded.SecretSha256 == record.SecretSha256, "secret hash");
    Assert(loaded.LastUsedAt is null, "last used");
});

Run("store-replace-volume", () => {
    var path = NewStorePath();
    var store = new UsbKeyStore(path);
    var first = MakeRecord(HexId(1), VolumeGuid(1));
    var second = MakeRecord(HexId(2), VolumeGuid(1).ToUpperInvariant());
    store.AddOrReplace(first, out _);
    store.AddOrReplace(second, out var replaced);
    Assert(replaced, "replace flag");
    Assert(store.Count == 1, "count");
    Assert(store.FindByKeyId(first.KeyId) is null, "old key still present");
    Assert(store.FindByKeyId(second.KeyId) is not null, "new key missing");

    var reloaded = new UsbKeyStore(path);
    reloaded.Load();
    Assert(reloaded.Count == 1, "reload count");
    Assert(reloaded.FindByKeyId(second.KeyId) is not null, "replacement not persisted");
});

Run("store-remove", () => {
    var path = NewStorePath();
    var store = new UsbKeyStore(path);
    var record = MakeRecord(HexId(1), VolumeGuid(1));
    store.AddOrReplace(record, out _);
    Assert(store.Remove(record.KeyId), "first remove");
    Assert(store.Count == 0, "count");
    Assert(!store.Remove(record.KeyId), "second remove");

    var reloaded = new UsbKeyStore(path);
    reloaded.Load();
    Assert(reloaded.Count == 0, "removal not persisted");
});

Run("store-limit", () => {
    var store = new UsbKeyStore(NewStorePath());
    for (var i = 1; i <= 16; i++)
    {
        store.AddOrReplace(MakeRecord(HexId(i), VolumeGuid(i)), out _);
    }

    Assert(store.Count == 16, "expected 16");
    var limited = false;
    try
    {
        store.AddOrReplace(MakeRecord(HexId(17), VolumeGuid(17)), out _);
    }
    catch (InvalidOperationException ex)
    {
        limited = ex.Message == "limit_reached";
    }

    Assert(limited, "limit not enforced");
    Assert(store.Count == 16, "count after limit");
    store.AddOrReplace(MakeRecord(HexId(99), VolumeGuid(1)), out var replaced);
    Assert(replaced, "replace at limit");
    Assert(store.Count == 16, "count after replace at limit");
});

Run("store-backup", () => {
    var path = NewStorePath();
    var store = new UsbKeyStore(path);
    var first = MakeRecord(HexId(1), VolumeGuid(1));
    var second = MakeRecord(HexId(2), VolumeGuid(2));
    store.AddOrReplace(first, out _);
    store.AddOrReplace(second, out _);

    var backupPath = path + ".bak";
    Assert(File.Exists(backupPath), "backup missing");
    File.WriteAllText(path, "{ broken");

    var reloaded = new UsbKeyStore(path);
    reloaded.Load();
    Assert(reloaded.Count == 1, "recovered count");
    Assert(reloaded.FindByKeyId(first.KeyId) is not null, "recovered key");
    Assert(reloaded.FindByKeyId(second.KeyId) is null, "backup predates second write");
    var repaired = File.ReadAllText(path);
    Assert(!repaired.Contains("broken"), "main file not repaired");
    Assert(repaired.Contains(first.KeyId), "repaired file missing key");
});

Run("store-touch", () => {
    var path = NewStorePath();
    var store = new UsbKeyStore(path);
    var record = MakeRecord(HexId(1), VolumeGuid(1));
    store.AddOrReplace(record, out _);
    var at = new DateTimeOffset(2026, 12, 8, 1, 2, 3, TimeSpan.Zero);
    store.Touch(record.KeyId, at);
    Assert(store.FindByKeyId(record.KeyId)!.LastUsedAt == at, "touch not applied");

    var reloaded = new UsbKeyStore(path);
    reloaded.Load();
    Assert(reloaded.FindByKeyId(record.KeyId)!.LastUsedAt == at, "touch not persisted");
});

Console.WriteLine(failures == 0 ? "UsbKeyProbe: PASS" : $"UsbKeyProbe: FAIL ({failures})");
try { Directory.Delete(root, true); } catch { }
return failures == 0 ? 0 : 1;

void Run(string name, Action test)
{
    try
    {
        test();
        Console.WriteLine($"{name}: PASS");
    }
    catch (Exception ex)
    {
        failures++;
        Console.WriteLine($"{name}: FAIL {ex.Message}");
    }
}

void Assert(bool condition, string detail)
{
    if (!condition)
    {
        throw new Exception(detail);
    }
}

string ValidJson(int version = 1, string keyId = testKeyId, byte[]? secret = null)
{
    var encoded = Convert.ToBase64String(secret ?? testSecret).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    return $"{{\"v\":{version},\"type\":\"bandkey-usb-key\",\"keyId\":\"{keyId}\",\"secret\":\"{encoded}\"}}";
}

string WriteToken(string json) => WriteRaw(Encoding.UTF8.GetBytes(json));

string WriteRaw(byte[] bytes)
{
    var path = Path.Combine(root, $"token-{fileCounter++}.json");
    File.WriteAllBytes(path, bytes);
    return path;
}

string NewStorePath()
{
    var dir = Path.Combine(root, $"store-{storeCounter++}");
    Directory.CreateDirectory(dir);
    return Path.Combine(dir, "usb-keys.json");
}

string HexId(int value) => value.ToString("x").PadLeft(32, '0');

string VolumeGuid(int value) => $@"\\?\Volume{{{value:D8}-0000-0000-0000-000000000000}}\";

UsbKeyRecord MakeRecord(string keyId, string volumeGuid, string volumeSerial = "12345678")
{
    return new UsbKeyRecord(
        keyId,
        "测试钥匙",
        "BANDKEY",
        new string('a', 64),
        volumeGuid,
        volumeSerial,
        "TESTDISK0001",
        true,
        new DateTimeOffset(2026, 12, 8, 0, 0, 0, TimeSpan.Zero),
        null);
}
