using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using BandKeyService;

const string testKeyId = "0123456789abcdef0123456789abcdef";
var testSecret = Enumerable.Repeat((byte)0x01, 32).ToArray();
var expectedHash = Convert.ToHexStringLower(SHA256.HashData(testSecret));

var root = Path.Combine(Path.GetTempPath(), "bandkey-usbkey-probe-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var fileCounter = 0;
var storeCounter = 0;
var volumeCounter = 0;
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

Run("token-locked", () => {
    var volumeRoot = NewVolumeRoot();
    WriteTokenAt(volumeRoot, ValidJson());
    var path = TokenPathFor(volumeRoot);

    using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
    {
        Assert(!UsbKeyToken.TryRead(path, out _, out var error) && error == "read_error", error);
        Assert(
            !UsbKeyToken.TryRead(path, out _, out var flagError, out var transientIo) &&
            transientIo &&
            flagError == "read_error",
            flagError);
    }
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

Run("disk-serial-error-classification", () => {
    Assert(UsbVolumeIdentity.IsUnsupportedDiskSerialError(1), "invalid function");
    Assert(UsbVolumeIdentity.IsUnsupportedDiskSerialError(50), "not supported");
    Assert(UsbVolumeIdentity.IsUnsupportedDiskSerialError(87), "invalid parameter");
    Assert(!UsbVolumeIdentity.IsUnsupportedDiskSerialError(21), "not ready must be transient");
    Assert(!UsbVolumeIdentity.IsUnsupportedDiskSerialError(23), "crc must be transient");
    Assert(!UsbVolumeIdentity.IsUnsupportedDiskSerialError(1117), "io device must be transient");
    Assert(!UsbVolumeIdentity.IsUnsupportedDiskSerialError(1167), "disconnected must be transient");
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

Run("notifier-windows-smoke", () => {
    using var notifier = new WindowsUsbVolumeChangeNotifier();
    using var cts = new CancellationTokenSource(50);
    var canceled = false;
    try
    {
        notifier.WaitForChangeAsync(cts.Token).GetAwaiter().GetResult();
    }
    catch (OperationCanceledException)
    {
        canceled = true;
    }

    Assert(canceled, "wait was not canceled");
    using var silent = new SilentUsbVolumeChangeNotifier();
    using var cts2 = new CancellationTokenSource(30);
    var silentCanceled = false;
    try
    {
        silent.WaitForChangeAsync(cts2.Token).GetAwaiter().GetResult();
    }
    catch (OperationCanceledException)
    {
        silentCanceled = true;
    }

    Assert(silentCanceled, "silent wait was not canceled");
    using var polling = new PollingUsbVolumeChangeNotifier(TimeSpan.FromMilliseconds(10));
    var watch = System.Diagnostics.Stopwatch.StartNew();
    polling.WaitForChangeAsync(CancellationToken.None).GetAwaiter().GetResult();
    Assert(watch.ElapsedMilliseconds >= 5, "polling returned too early");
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

Run("store-backup-preserved", () => {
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

    // The recovery write must not replace the good backup with the corrupt main file.
    var backupJson = File.ReadAllText(backupPath);
    using (var document = System.Text.Json.JsonDocument.Parse(backupJson))
    {
        var keys = document.RootElement.GetProperty("keys");
        Assert(keys.GetArrayLength() == 1, "backup overwritten with corrupt main");
        Assert(keys[0].GetProperty("keyId").GetString() == first.KeyId, "backup lost key");
    }

    // A second corruption of the repaired main file still recovers from the intact backup.
    File.WriteAllText(path, "{ broken again");
    var reloadedAgain = new UsbKeyStore(path);
    reloadedAgain.Load();
    Assert(reloadedAgain.Count == 1, "second recovery count");
    Assert(reloadedAgain.FindByKeyId(first.KeyId) is not null, "second recovery key");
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

Run("enroll-register", () => {
    var volumeRoot = NewVolumeRoot();
    var source = new FakeVolumeSource(volumeRoot, VolumeGuid(1), 0x12345678, "BANDKEY-TEST", "TESTDISK0001");
    var storePath = NewStorePath();
    var store = new UsbKeyStore(storePath);
    var enrollment = new UsbKeyEnrollment(source, store);
    WriteTokenAt(volumeRoot, ValidJson());

    var result = enrollment.Register(volumeRoot, "  测试 U 盘  ");
    Assert(result.Error is null, result.Error ?? "error");
    Assert(result.Key is not null, "key missing");
    var key = result.Key!;
    Assert(key.KeyId == testKeyId, "keyId");
    Assert(key.Name == "测试 U 盘", "name");
    Assert(key.VolumeLabel == "BANDKEY-TEST", "volume label");
    Assert(key.SecretSha256 == expectedHash, "secret hash");
    Assert(key.VolumeGuid == source.VolumeGuid, "volume guid");
    Assert(key.VolumeSerial == "12345678", "volume serial");
    Assert(key.DiskSerial == "TESTDISK0001", "disk serial");
    Assert(key.DiskSerialBound, "disk serial bound");
    Assert(key.CreatedAt != default, "created at");
    Assert(key.LastUsedAt is null, "last used");
    Assert(store.Count == 1, "store count");

    var reloaded = new UsbKeyStore(storePath);
    reloaded.Load();
    Assert(reloaded.Count == 1, "reload count");
    Assert(reloaded.FindByKeyId(testKeyId) is not null, "reload key");
});

Run("enroll-check", () => {
    var volumeRoot = NewVolumeRoot();
    var source = new FakeVolumeSource(volumeRoot, VolumeGuid(2), 0x12345678, "BANDKEY-TEST", "TESTDISK0001");
    var store = new UsbKeyStore(NewStorePath());
    var enrollment = new UsbKeyEnrollment(source, store);
    WriteTokenAt(volumeRoot, ValidJson());

    var unbound = enrollment.Check(volumeRoot);
    Assert(unbound.Ok, unbound.Error ?? "not ok");
    Assert(!unbound.Bound, "bound before register");
    Assert(unbound.HasTokenFile, "token file");
    Assert(unbound.KeyId is null, "key id");
    Assert(unbound.Name is null, "name");
    Assert(unbound.DriveLetter == volumeRoot, "drive letter");
    Assert(unbound.VolumeLabel == "BANDKEY-TEST", "volume label");
    Assert(unbound.Error is null, "error");

    Assert(enrollment.Register(volumeRoot, "已绑定").Error is null, "register");
    var bound = enrollment.Check(volumeRoot);
    Assert(bound.Ok, "bound ok");
    Assert(bound.Bound, "bound flag");
    Assert(bound.KeyId == testKeyId, "bound key id");
    Assert(bound.Name == "已绑定", "bound name");

    var emptyVolume = NewVolumeRoot();
    var emptySource = new FakeVolumeSource(emptyVolume, VolumeGuid(3), 0x12345678, "EMPTY", "TESTDISK0001");
    var noToken = new UsbKeyEnrollment(emptySource, store).Check(emptyVolume);
    Assert(noToken.Ok && !noToken.HasTokenFile, "missing token file");

    var missing = enrollment.Check(Path.Combine(root, "not-a-volume-" + Guid.NewGuid().ToString("N")));
    Assert(!missing.Ok && missing.Error == "not_removable", missing.Error ?? "missing error");
    Assert(!missing.HasTokenFile, "missing has token");
});

Run("check-drive-letter", () => {
    var source = new FakeVolumeSource(@"E:\", VolumeGuid(31), 0x12345678, "USB", "TESTDISK0001");
    var enrollment = new UsbKeyEnrollment(source, new UsbKeyStore(NewStorePath()));

    var check = enrollment.Check(@"E:\");
    Assert(check.Ok, check.Error ?? "not ok");
    Assert(check.DriveLetter == "E:", check.DriveLetter ?? "null");
});

Run("enroll-default-name", () => {
    var setup = NewEnrollment(4, volumeLabel: "VOL-LABEL");
    var byLabel = setup.Enrollment.Register(setup.VolumeRoot, "   ");
    Assert(byLabel.Error is null, byLabel.Error ?? "error");
    Assert(byLabel.Key!.Name == "VOL-LABEL", byLabel.Key.Name);

    setup.Source.VolumeLabel = "";
    var byDefault = setup.Enrollment.Register(setup.VolumeRoot, "");
    Assert(byDefault.Key!.Name == "U 盘钥匙", byDefault.Key.Name);

    var longName = new string('长', 80);
    var truncated = setup.Enrollment.Register(setup.VolumeRoot, longName);
    Assert(truncated.Key!.Name == new string('长', 64), "truncate");
});

Run("probe-match", () => {
    var setup = NewEnrollment(5);
    Assert(setup.Enrollment.Register(setup.VolumeRoot, "匹配").Error is null, "register");

    UsbKeyProbeResult result = ((IUsbKeyProbe)setup.Enrollment).Probe(setup.Source.Volume);
    Assert(result.Status == UsbProbeStatus.Matched, "status " + result.Status);
    Assert(result.Key is not null, "key");
    Assert(result.Key!.KeyId == testKeyId, "key id");
});

Run("probe-secret-mismatch", () => {
    var setup = NewEnrollment(6);
    Assert(setup.Enrollment.Register(setup.VolumeRoot, "x").Error is null, "register");
    WriteTokenAt(setup.VolumeRoot, ValidJson(secret: Enumerable.Repeat((byte)0x02, 32).ToArray()));

    var result = setup.Enrollment.Probe(setup.Source.Volume);
    Assert(result.Status == UsbProbeStatus.Ignored && result.Reason == "secret_mismatch", result.Status + "/" + result.Reason);
    Assert(result.Key is null, "key");
});

Run("probe-volume-mismatch", () => {
    var setup = NewEnrollment(7);
    Assert(setup.Enrollment.Register(setup.VolumeRoot, "x").Error is null, "register");

    var other = new FakeVolumeSource(setup.VolumeRoot, VolumeGuid(70), 0x12345678, "BANDKEY-TEST", "TESTDISK0001");
    var result = new UsbKeyEnrollment(other, setup.Store).Probe(other.Volume);
    Assert(result.Status == UsbProbeStatus.Ignored && result.Reason == "volume_mismatch", result.Status + "/" + result.Reason);
});

Run("probe-disk-mismatch", () => {
    var setup = NewEnrollment(8);
    Assert(setup.Enrollment.Register(setup.VolumeRoot, "x").Error is null, "register");
    setup.Source.DiskSerial = "OTHERDISK99";

    var result = setup.Enrollment.Probe(setup.Source.Volume);
    Assert(result.Status == UsbProbeStatus.Ignored && result.Reason == "disk_mismatch", result.Status + "/" + result.Reason);
});

Run("probe-unbound-disk", () => {
    var setup = NewEnrollment(9, diskSerial: "00000000");
    var registered = setup.Enrollment.Register(setup.VolumeRoot, "仅卷标识");
    Assert(registered.Error is null, registered.Error ?? "error");
    Assert(!registered.Key!.DiskSerialBound, "bound flag");
    Assert(registered.Key.DiskSerial is null, "disk serial");

    setup.Source.DiskSerial = "ANOTHERDISK";
    var result = setup.Enrollment.Probe(setup.Source.Volume);
    Assert(result.Status == UsbProbeStatus.Matched, "status " + result.Status);
});

Run("probe-transient", () => {
    var setup = NewEnrollment(10);
    Assert(setup.Enrollment.Register(setup.VolumeRoot, "x").Error is null, "register");
    setup.Source.ThrowOnDescribe = true;

    var result = setup.Enrollment.Probe(setup.Source.Volume);
    Assert(result.Status == UsbProbeStatus.Transient && result.Reason == "read_error", result.Status + "/" + result.Reason);
    Assert(result.Key is null, "key");
});

Run("probe-token-locked", () => {
    var setup = NewEnrollment(13);
    Assert(setup.Enrollment.Register(setup.VolumeRoot, "锁定").Error is null, "register");

    using (new FileStream(TokenPathFor(setup.VolumeRoot), FileMode.Open, FileAccess.Read, FileShare.None))
    {
        var result = setup.Enrollment.Probe(setup.Source.Volume);
        Assert(
            result.Status == UsbProbeStatus.Transient && result.Reason == "read_error",
            result.Status + "/" + result.Reason);
    }
});

Run("register-token-errors", () => {
    var volumeRoot = NewVolumeRoot();
    var source = new FakeVolumeSource(volumeRoot, VolumeGuid(11), 0x12345678, "BANDKEY-TEST", "TESTDISK0001");
    var enrollment = new UsbKeyEnrollment(source, new UsbKeyStore(NewStorePath()));

    var missing = enrollment.Register(volumeRoot, "x");
    Assert(missing.Key is null && missing.Error == "token_missing", missing.Error ?? "missing");

    WriteRawAt(volumeRoot, new byte[5000]);
    var invalid = enrollment.Register(volumeRoot, "x");
    Assert(invalid.Key is null && invalid.Error == "token_invalid", invalid.Error ?? "invalid");
});

Run("register-transient", () => {
    var setup = NewEnrollment(12);
    setup.Source.ThrowOnDescribe = true;

    var result = setup.Enrollment.Register(setup.VolumeRoot, "x");
    Assert(result.Key is null && result.Error == "read_error", result.Error ?? "no error");
    Assert(setup.Store.Count == 0, "store written on identity read failure");

    setup.Source.ThrowOnDescribe = false;
    setup.Source.ThrowWin32OnDescribe = true;
    var win32 = setup.Enrollment.Register(setup.VolumeRoot, "x");
    Assert(win32.Key is null && win32.Error == "read_error", win32.Error ?? "no win32 error");
    Assert(setup.Store.Count == 0, "store written on win32 read failure");
});

Run("check-transient", () => {
    var setup = NewEnrollment(15);
    setup.Source.ThrowOnDescribe = true;

    var result = setup.Enrollment.Check(setup.VolumeRoot);
    Assert(!result.Ok && result.Error == "read_error", result.Error ?? "no error");
    Assert(setup.Store.Count == 0, "store written on check failure");

    setup.Source.ThrowOnDescribe = false;
    setup.Source.ThrowWin32OnDescribe = true;
    var win32 = setup.Enrollment.Check(setup.VolumeRoot);
    Assert(!win32.Ok && win32.Error == "read_error", win32.Error ?? "no win32 error");
});

Run("register-token-locked", () => {
    var setup = NewEnrollment(14);

    using (new FileStream(TokenPathFor(setup.VolumeRoot), FileMode.Open, FileAccess.Read, FileShare.None))
    {
        var result = setup.Enrollment.Register(setup.VolumeRoot, "锁定");
        Assert(result.Key is null && result.Error == "read_error", result.Error ?? "no error");
    }
});

Run("register-limit", () => {
    var store = new UsbKeyStore(NewStorePath());
    for (var i = 1; i <= 16; i++)
    {
        store.AddOrReplace(MakeRecord(HexId(i), VolumeGuid(i)), out _);
    }

    var volumeRoot = NewVolumeRoot();
    var source = new FakeVolumeSource(volumeRoot, VolumeGuid(17), 0x12345678, "BANDKEY-TEST", "TESTDISK0001");
    var enrollment = new UsbKeyEnrollment(source, store);
    WriteTokenAt(volumeRoot, ValidJson());

    var result = enrollment.Register(volumeRoot, "溢出");
    Assert(result.Key is null && result.Error == "limit_reached", result.Error ?? "no error");
    Assert(store.Count == 16, "count");
});

Run("watcher-triggers-once", () => {
    var guid = VolumeGuid(101);
    var record = MakeRecord(HexId(101), guid);
    var store = new UsbKeyStore(NewStorePath());
    store.AddOrReplace(record, out _);
    var source = new MutableVolumeSource(guid, NewVolumeRoot());
    var probe = new FakeProbe(_ => UsbKeyProbeResult.Matched(record));
    var auto = new AutoUnlockState(() => true);
    var activity = new UnlockActivityState();
    var outcomes = new UnlockOutcomeStore();
    var watcher = NewWatcher(
        source, probe, store, auto, new FakeGate { IsUnlockScenarioActive = true },
        () => true, activity, outcomes, new ManualTimeProvider());
    var requests = 0;
    auto.AutoUnlockRequested += () => requests++;

    TickUntil(watcher, () => requests >= 1);
    Assert(requests == 1, "requests " + requests);
    var requestId = auto.PendingAutoUnlockRequestId;
    Assert(requestId is not null, "pending request missing");
    var latest = outcomes.Latest();
    Assert(latest?.RequestId == requestId.Value && latest?.State == UnlockOutcomeStore.Accepted,
        "outcome not accepted");
    Assert(store.FindByKeyId(HexId(101))!.LastUsedAt is not null, "touch missing");
    Assert(activity.Snapshot().LastUnlockMethod == "usb", "activity " + activity.Snapshot().LastUnlockMethod);

    auto.TryAcknowledge(requestId.Value);
    source.SetGuid(guid.ToLowerInvariant());
    for (var i = 0; i < 6; i++)
    {
        Tick(watcher);
        Thread.Yield();
    }

    Assert(requests == 1, "retriggered " + requests);
    DisposeWatcher(watcher);
});

Run("watcher-seed-no-trigger", () => {
    var guid = VolumeGuid(110);
    var record = MakeRecord(HexId(110), guid);
    var store = new UsbKeyStore(NewStorePath());
    store.AddOrReplace(record, out _);
    var probe = new FakeProbe(_ => UsbKeyProbeResult.Matched(record));
    var auto = new AutoUnlockState(() => true);
    var watcher = NewWatcher(
        new TestUsbVolumeSource(NewVolumeRoot()), probe, store, auto,
        new FakeGate { IsUnlockScenarioActive = true }, () => true,
        new UnlockActivityState(), new UnlockOutcomeStore(), new ManualTimeProvider());
    var requests = 0;
    auto.AutoUnlockRequested += () => requests++;

    watcher.Seed();
    for (var i = 0; i < 6; i++)
    {
        Tick(watcher);
        Thread.Yield();
    }

    Assert(probe.Calls == 0, "probe calls " + probe.Calls);
    Assert(requests == 0, "requests " + requests);
    DisposeWatcher(watcher);
});

Run("watcher-not-locked", () => {
    var record = MakeRecord(HexId(120), VolumeGuid(120));
    var gate = new FakeGate { IsUnlockScenarioActive = false };
    var probe = new FakeProbe(_ => UsbKeyProbeResult.Matched(record));
    var auto = new AutoUnlockState(() => true);
    var watcher = NewWatcher(
        new MutableVolumeSource(VolumeGuid(120), NewVolumeRoot()), probe,
        StoreWith(record), auto, gate, () => true,
        new UnlockActivityState(), new UnlockOutcomeStore(), new ManualTimeProvider());
    var requests = 0;
    auto.AutoUnlockRequested += () => requests++;

    for (var i = 0; i < 3; i++)
    {
        Tick(watcher);
        Thread.Yield();
    }

    Assert(probe.Calls == 0, "probing while not locked");
    gate.IsUnlockScenarioActive = true;
    for (var i = 0; i < 5; i++)
    {
        Tick(watcher);
        Thread.Yield();
    }

    Assert(probe.Calls == 0, "consumed volume probed after unlock");
    Assert(requests == 0, "requests " + requests);
    DisposeWatcher(watcher);

    var usable = false;
    var record2 = MakeRecord(HexId(121), VolumeGuid(121));
    var probe2 = new FakeProbe(_ => UsbKeyProbeResult.Matched(record2));
    var auto2 = new AutoUnlockState(() => true);
    var watcher2 = NewWatcher(
        new MutableVolumeSource(VolumeGuid(121), NewVolumeRoot()), probe2,
        StoreWith(record2), auto2, new FakeGate { IsUnlockScenarioActive = true },
        () => usable, new UnlockActivityState(), new UnlockOutcomeStore(), new ManualTimeProvider());
    var requests2 = 0;
    auto2.AutoUnlockRequested += () => requests2++;

    for (var i = 0; i < 3; i++)
    {
        Tick(watcher2);
        Thread.Yield();
    }

    Assert(probe2.Calls == 0, "probing without usable credentials");
    usable = true;
    for (var i = 0; i < 5; i++)
    {
        Tick(watcher2);
        Thread.Yield();
    }

    Assert(probe2.Calls == 0, "consumed volume probed after credentials usable");
    Assert(requests2 == 0, "credentials requests " + requests2);
    DisposeWatcher(watcher2);

    var record3 = MakeRecord(HexId(122), VolumeGuid(122));
    var probe3 = new FakeProbe(_ => UsbKeyProbeResult.Matched(record3));
    var auto3 = new AutoUnlockState(() => true);
    auto3.MarkPasswordFailed();
    var watcher3 = NewWatcher(
        new MutableVolumeSource(VolumeGuid(122), NewVolumeRoot()), probe3,
        StoreWith(record3), auto3, new FakeGate { IsUnlockScenarioActive = true },
        () => true, new UnlockActivityState(), new UnlockOutcomeStore(), new ManualTimeProvider());
    var requests3 = 0;
    auto3.AutoUnlockRequested += () => requests3++;

    for (var i = 0; i < 3; i++)
    {
        Tick(watcher3);
        Thread.Yield();
    }

    Assert(probe3.Calls == 0, "probing with rejected credentials");
    auto3.ClearPasswordFailure();
    for (var i = 0; i < 5; i++)
    {
        Tick(watcher3);
        Thread.Yield();
    }

    Assert(probe3.Calls == 0, "consumed volume probed after credential reset");
    Assert(requests3 == 0, "rejected requests " + requests3);
    DisposeWatcher(watcher3);
});

Run("watcher-replug", () => {
    var guid = VolumeGuid(201);
    var record = MakeRecord(HexId(201), guid);
    var source = new MutableVolumeSource(guid, NewVolumeRoot());
    var probe = new FakeProbe(_ => UsbKeyProbeResult.Matched(record));
    var auto = new AutoUnlockState(() => true);
    var watcher = NewWatcher(
        source, probe, StoreWith(record), auto,
        new FakeGate { IsUnlockScenarioActive = true }, () => true,
        new UnlockActivityState(), new UnlockOutcomeStore(), new ManualTimeProvider());
    var requests = 0;
    auto.AutoUnlockRequested += () => requests++;
    Assert(!watcher.SupportsReplugTest, "mutable source reports replug support");

    TickUntil(watcher, () => requests >= 1);
    Assert(requests == 1, "first insertion " + requests);
    auto.TryAcknowledge(auto.PendingAutoUnlockRequestId!.Value);

    // A real unplug is detected after two consecutive missing enumeration rounds.
    source.Detach();
    Tick(watcher);
    Assert(requests == 1, "triggered while detached");
    Tick(watcher);
    Assert(requests == 1, "triggered while detached twice");

    source.Attach(guid, NewVolumeRoot());
    TickUntil(watcher, () => requests >= 2);
    Assert(requests == 2, "replug " + requests);
    auto.TryAcknowledge(auto.PendingAutoUnlockRequestId!.Value);
    DisposeWatcher(watcher);

    var testSource = new TestUsbVolumeSource(NewVolumeRoot());
    var record2 = MakeRecord(HexId(202), TestUsbVolumeSource.SyntheticVolumeGuid);
    var auto2 = new AutoUnlockState(() => true);
    var watcher2 = NewWatcher(
        testSource, new FakeProbe(_ => UsbKeyProbeResult.Matched(record2)),
        StoreWith(record2), auto2, new FakeGate { IsUnlockScenarioActive = true },
        () => true, new UnlockActivityState(), new UnlockOutcomeStore(), new ManualTimeProvider());
    var requests2 = 0;
    auto2.AutoUnlockRequested += () => requests2++;
    Assert(watcher2.SupportsReplugTest, "test source missing replug support");

    TickUntil(watcher2, () => requests2 >= 1);
    Assert(requests2 == 1, "test source first insertion " + requests2);
    auto2.TryAcknowledge(auto2.PendingAutoUnlockRequestId!.Value);
    watcher2.ReplugAsync().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
    TickUntil(watcher2, () => requests2 >= 2);
    Assert(requests2 == 2, "replug async " + requests2);
    auto2.TryAcknowledge(auto2.PendingAutoUnlockRequestId!.Value);
    DisposeWatcher(watcher2);
});

Run("watcher-pending", () => {
    var record = MakeRecord(HexId(210), VolumeGuid(210));
    var auto = new AutoUnlockState(() => true);
    var existing = auto.RequestAutoUnlock();
    Assert(existing > 0, "setup request");
    var probe = new FakeProbe(_ => UsbKeyProbeResult.Matched(record));
    var watcher = NewWatcher(
        new MutableVolumeSource(VolumeGuid(210), NewVolumeRoot()), probe,
        StoreWith(record), auto, new FakeGate { IsUnlockScenarioActive = true },
        () => true, new UnlockActivityState(), new UnlockOutcomeStore(), new ManualTimeProvider());
    var requests = 0;
    auto.AutoUnlockRequested += () => requests++;

    for (var i = 0; i < 5; i++)
    {
        Tick(watcher);
        Thread.Yield();
    }

    Assert(probe.Calls == 0, "probe calls " + probe.Calls);
    Assert(requests == 0, "new requests " + requests);
    Assert(auto.PendingAutoUnlockRequestId == existing, "pending window replaced");

    auto.CancelPendingAutoUnlock();
    for (var i = 0; i < 5; i++)
    {
        Tick(watcher);
        Thread.Yield();
    }

    Assert(probe.Calls == 0, "consumed volume probed after pending cleared");
    Assert(requests == 0, "requests after pending cleared " + requests);
    DisposeWatcher(watcher);
});

Run("watcher-multiple", () => {
    var guidA = VolumeGuid(301);
    var guidB = VolumeGuid(302).ToLowerInvariant();
    var recordA = MakeRecord(HexId(301), guidA);
    var recordB = MakeRecord(HexId(302), guidB);
    var store = StoreWith(recordA, recordB);
    var source = new MutableVolumeSource(guidA, NewVolumeRoot());
    source.Attach(guidB, NewVolumeRoot());
    var probe = new FakeProbe(volume => UsbKeyProbeResult.Matched(store.FindByVolume(volume.VolumeGuid)!));
    var auto = new AutoUnlockState(() => true);
    var watcher = NewWatcher(
        source, probe, store, auto, new FakeGate { IsUnlockScenarioActive = true },
        () => true, new UnlockActivityState(), new UnlockOutcomeStore(), new ManualTimeProvider());
    var requests = 0;
    auto.AutoUnlockRequested += () => requests++;

    TickUntil(watcher, () => probe.Calls >= 2);
    TickUntil(watcher, () => requests >= 1);
    for (var i = 0; i < 6; i++)
    {
        Tick(watcher);
        Thread.Yield();
    }

    Assert(requests == 1, "multiple insertions triggered " + requests);
    if (auto.PendingAutoUnlockRequestId is { } requestId)
    {
        auto.TryAcknowledge(requestId);
    }

    DisposeWatcher(watcher);
});

Run("watcher-multiple-delayed", () => {
    var guidA = VolumeGuid(311);
    var guidB = VolumeGuid(312);
    var recordA = MakeRecord(HexId(311), guidA);
    var recordB = MakeRecord(HexId(312), guidB);
    var store = StoreWith(recordA, recordB);
    var source = new MutableVolumeSource(guidA, NewVolumeRoot());
    source.Attach(guidB, NewVolumeRoot());
    var bStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    var bGate = new TaskCompletionSource<UsbKeyProbeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
    var probe = new FakeProbe(volume =>
    {
        if (string.Equals(volume.VolumeGuid, guidA, StringComparison.OrdinalIgnoreCase))
        {
            return UsbKeyProbeResult.Matched(recordA);
        }

        bStarted.TrySetResult(true);
        return bGate.Task.GetAwaiter().GetResult();
    });
    var auto = new AutoUnlockState(() => true);
    var watcher = NewWatcher(
        source, probe, store, auto, new FakeGate { IsUnlockScenarioActive = true },
        () => true, new UnlockActivityState(), new UnlockOutcomeStore(), new ManualTimeProvider());
    var requests = 0;
    auto.AutoUnlockRequested += () => requests++;

    TickUntil(watcher, () => requests >= 1);
    Assert(requests == 1, "first same-round trigger " + requests);
    Assert(bStarted.Task.Wait(TimeSpan.FromSeconds(5)), "second probe did not start");
    auto.TryAcknowledge(auto.PendingAutoUnlockRequestId!.Value);

    bGate.TrySetResult(UsbKeyProbeResult.Matched(recordB));
    for (var i = 0; i < 8; i++)
    {
        Tick(watcher);
        Thread.Yield();
    }

    Assert(requests == 1, "delayed same-round volume stacked " + requests);
    Assert(store.FindByKeyId(HexId(312))!.LastUsedAt is null, "delayed volume touched");
    DisposeWatcher(watcher);
});

Run("watcher-later-round-triggers", () => {
    var guidA = VolumeGuid(321);
    var guidB = VolumeGuid(322);
    var recordA = MakeRecord(HexId(321), guidA);
    var recordB = MakeRecord(HexId(322), guidB);
    var store = StoreWith(recordA, recordB);
    var source = new MutableVolumeSource(guidA, NewVolumeRoot());
    var probe = new FakeProbe(volume => UsbKeyProbeResult.Matched(
        string.Equals(volume.VolumeGuid, guidA, StringComparison.OrdinalIgnoreCase) ? recordA : recordB));
    var auto = new AutoUnlockState(() => true);
    var watcher = NewWatcher(
        source, probe, store, auto, new FakeGate { IsUnlockScenarioActive = true },
        () => true, new UnlockActivityState(), new UnlockOutcomeStore(), new ManualTimeProvider());
    var requests = 0;
    auto.AutoUnlockRequested += () => requests++;

    TickUntil(watcher, () => requests >= 1);
    Assert(requests == 1, "first insertion " + requests);
    auto.TryAcknowledge(auto.PendingAutoUnlockRequestId!.Value);

    source.Attach(guidB, NewVolumeRoot());
    TickUntil(watcher, () => requests >= 2);
    Assert(requests == 2, "later round did not trigger " + requests);
    auto.TryAcknowledge(auto.PendingAutoUnlockRequestId!.Value);
    DisposeWatcher(watcher);
});

Run("watcher-transient-retry", () => {
    var record = MakeRecord(HexId(310), VolumeGuid(310));
    var calls = 0;
    var probe = new FakeProbe(_ => Interlocked.Increment(ref calls) == 1
        ? UsbKeyProbeResult.Transient("read_error")
        : UsbKeyProbeResult.Matched(record));
    var auto = new AutoUnlockState(() => true);
    var watcher = NewWatcher(
        new MutableVolumeSource(VolumeGuid(310), NewVolumeRoot()), probe,
        StoreWith(record), auto, new FakeGate { IsUnlockScenarioActive = true },
        () => true, new UnlockActivityState(), new UnlockOutcomeStore(), new ManualTimeProvider());
    var requests = 0;
    auto.AutoUnlockRequested += () => requests++;

    TickUntil(watcher, () => requests >= 1);
    Assert(requests == 1, "transient retry requests " + requests);
    Assert(probe.Calls >= 2, "transient not retried " + probe.Calls);
    auto.TryAcknowledge(auto.PendingAutoUnlockRequestId!.Value);
    DisposeWatcher(watcher);
});

Run("watcher-transient-timeout", () => {
    var record = MakeRecord(HexId(320), VolumeGuid(320));
    var probe = new FakeProbe(_ => UsbKeyProbeResult.Transient("read_error"));
    var auto = new AutoUnlockState(() => true);
    var time = new ManualTimeProvider();
    var watcher = NewWatcher(
        new MutableVolumeSource(VolumeGuid(320), NewVolumeRoot()), probe,
        StoreWith(record), auto, new FakeGate { IsUnlockScenarioActive = true },
        () => true, new UnlockActivityState(), new UnlockOutcomeStore(), time);
    var requests = 0;
    auto.AutoUnlockRequested += () => requests++;

    TickUntil(watcher, () => probe.Calls >= 1);
    Tick(watcher);
    Assert(requests == 0, "transient triggered " + requests);

    time.Advance(TimeSpan.FromSeconds(12));
    for (var i = 0; i < 10; i++)
    {
        Tick(watcher);
        Thread.Yield();
    }

    var settled = probe.Calls;
    for (var i = 0; i < 6; i++)
    {
        Tick(watcher);
        Thread.Yield();
    }

    Assert(probe.Calls == settled, "still probing after retry window " + probe.Calls);
    Assert(requests == 0, "transient timeout triggered " + requests);
    Assert(auto.PendingAutoUnlockRequestId is null, "transient timeout opened a window");
    DisposeWatcher(watcher);
});

Run("watcher-slow-probe", () => {
    var guidA = VolumeGuid(401);
    var guidB = VolumeGuid(402);
    var recordB = MakeRecord(HexId(402), guidB);
    var store = StoreWith(recordB);
    var source = new MutableVolumeSource(guidA, NewVolumeRoot());
    source.Attach(guidB, NewVolumeRoot());
    var blocked = new List<TaskCompletionSource<UsbKeyProbeResult>>();
    var probe = new FakeProbe(volume =>
    {
        if (string.Equals(volume.VolumeGuid, guidA, StringComparison.OrdinalIgnoreCase))
        {
            var gate = new TaskCompletionSource<UsbKeyProbeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (blocked)
            {
                blocked.Add(gate);
            }

            return gate.Task.GetAwaiter().GetResult();
        }

        return UsbKeyProbeResult.Matched(recordB);
    });
    var auto = new AutoUnlockState(() => true);
    var options = new UsbKeyWatcherOptions(
        TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(20), TimeSpan.FromSeconds(10));
    var watcher = NewWatcher(
        source, probe, store, auto, new FakeGate { IsUnlockScenarioActive = true },
        () => true, new UnlockActivityState(), new UnlockOutcomeStore(), new ManualTimeProvider(), options);
    var requests = 0;
    auto.AutoUnlockRequested += () => requests++;

    TickUntil(watcher, () => requests >= 1);
    Assert(requests == 1, "fast volume did not trigger while another probe blocks");
    Assert(store.FindByKeyId(HexId(402))!.LastUsedAt is not null, "fast volume touch missing");
    ReleaseProbes(blocked);
    DisposeWatcher(watcher);

    var time = new ManualTimeProvider();
    var blocked2 = new List<TaskCompletionSource<UsbKeyProbeResult>>();
    var probe2 = new FakeProbe(_ =>
    {
        var gate = new TaskCompletionSource<UsbKeyProbeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (blocked2)
        {
            blocked2.Add(gate);
        }

        return gate.Task.GetAwaiter().GetResult();
    });
    var watcher2 = NewWatcher(
        new MutableVolumeSource(VolumeGuid(403), NewVolumeRoot()), probe2,
        new UsbKeyStore(NewStorePath()), new AutoUnlockState(() => true),
        new FakeGate { IsUnlockScenarioActive = true }, () => true,
        new UnlockActivityState(), new UnlockOutcomeStore(), time, options);

    TickUntil(watcher2, () => probe2.Calls >= 1);
    Assert(probe2.Calls == 1, "blocked probe restarted early " + probe2.Calls);
    time.Advance(TimeSpan.FromMilliseconds(30));
    Tick(watcher2);
    Assert(probe2.Calls == 1, "timed-out probe restarted while in flight " + probe2.Calls);
    time.Advance(TimeSpan.FromSeconds(11));
    Tick(watcher2);
    Assert(probe2.Calls == 1, "timed-out probe restarted after retry window " + probe2.Calls);
    ReleaseProbes(blocked2);
    for (var i = 0; i < 4; i++)
    {
        Tick(watcher2);
        Thread.Yield();
    }

    Assert(probe2.Calls == 1, "abandoned probe collected after release " + probe2.Calls);
    DisposeWatcher(watcher2);
});

Run("watcher-jitter", () => {
    var guid = VolumeGuid(501);
    var record = MakeRecord(HexId(501), guid);
    var source = new MutableVolumeSource(guid, NewVolumeRoot());
    var probe = new FakeProbe(_ => UsbKeyProbeResult.Matched(record));
    var auto = new AutoUnlockState(() => true);
    var watcher = NewWatcher(
        source, probe, StoreWith(record), auto,
        new FakeGate { IsUnlockScenarioActive = true }, () => true,
        new UnlockActivityState(), new UnlockOutcomeStore(), new ManualTimeProvider());
    var requests = 0;
    auto.AutoUnlockRequested += () => requests++;

    TickUntil(watcher, () => requests >= 1);
    Assert(requests == 1, "first insertion " + requests);
    auto.TryAcknowledge(auto.PendingAutoUnlockRequestId!.Value);

    // A single missing round is device jitter: keep the consumed state, do not retrigger.
    source.Detach();
    Tick(watcher);
    source.Attach(guid, NewVolumeRoot());
    for (var i = 0; i < 5; i++)
    {
        Tick(watcher);
        Thread.Yield();
    }

    Assert(requests == 1, "jitter retriggered " + requests);

    source.Detach();
    Tick(watcher);
    Tick(watcher);
    source.Attach(guid, NewVolumeRoot());
    TickUntil(watcher, () => requests >= 2);
    Assert(requests == 2, "reinsertion after two missing rounds not triggered " + requests);
    auto.TryAcknowledge(auto.PendingAutoUnlockRequestId!.Value);
    DisposeWatcher(watcher);
});

Run("watcher-touch-failure", () => {
    var guid = VolumeGuid(510);
    var record = MakeRecord(HexId(510), guid);
    var storePath = NewStorePath();
    var store = new UsbKeyStore(storePath);
    store.AddOrReplace(record, out _);
    var auto = new AutoUnlockState(() => true);
    var watcher = NewWatcher(
        new MutableVolumeSource(guid, NewVolumeRoot()),
        new FakeProbe(_ => UsbKeyProbeResult.Matched(record)),
        store, auto, new FakeGate { IsUnlockScenarioActive = true }, () => true,
        new UnlockActivityState(), new UnlockOutcomeStore(), new ManualTimeProvider());
    var requests = 0;
    auto.AutoUnlockRequested += () => requests++;

    // Holding the store file without delete sharing makes Touch's Save fail.
    using (new FileStream(storePath, FileMode.Open, FileAccess.Read, FileShare.Read))
    {
        TickUntil(watcher, () => requests >= 1);
        Assert(requests == 1, "trigger with failing touch " + requests);
        Assert(store.FindByKeyId(record.KeyId)!.LastUsedAt is null, "touch unexpectedly persisted");
        auto.TryAcknowledge(auto.PendingAutoUnlockRequestId!.Value);
        for (var i = 0; i < 6; i++)
        {
            Tick(watcher);
            Thread.Yield();
        }

        Assert(requests == 1, "touch failure retriggered " + requests);
    }

    DisposeWatcher(watcher);
});

Run("watcher-key-deleted-mid-probe", () => {
    var guid = VolumeGuid(520);
    var record = MakeRecord(HexId(520), guid);
    var store = StoreWith(record);
    var handlerDone = new ManualResetEventSlim(false);
    var probe = new FakeProbe(_ =>
    {
        store.Remove(record.KeyId);
        handlerDone.Set();
        return UsbKeyProbeResult.Matched(record);
    });
    var auto = new AutoUnlockState(() => true);
    var watcher = NewWatcher(
        new MutableVolumeSource(guid, NewVolumeRoot()), probe, store, auto,
        new FakeGate { IsUnlockScenarioActive = true }, () => true,
        new UnlockActivityState(), new UnlockOutcomeStore(), new ManualTimeProvider());
    var requests = 0;
    auto.AutoUnlockRequested += () => requests++;

    TickUntil(watcher, () => probe.Calls >= 1);
    Assert(handlerDone.Wait(TimeSpan.FromSeconds(5)), "probe handler did not finish");
    for (var i = 0; i < 8; i++)
    {
        Tick(watcher);
        Thread.Yield();
    }

    Assert(requests == 0, "deleted key triggered " + requests);
    Assert(probe.Calls == 1, "deleted key retried " + probe.Calls);
    Assert(auto.PendingAutoUnlockRequestId is null, "deleted key opened a window");
    DisposeWatcher(watcher);
});

Run("watcher-credential-rejected-mid-probe", () => {
    var guid = VolumeGuid(521);
    var record = MakeRecord(HexId(521), guid);
    var auto = new AutoUnlockState(() => true);
    var handlerDone = new ManualResetEventSlim(false);
    var probe = new FakeProbe(_ =>
    {
        auto.MarkPasswordFailed();
        handlerDone.Set();
        return UsbKeyProbeResult.Matched(record);
    });
    var watcher = NewWatcher(
        new MutableVolumeSource(guid, NewVolumeRoot()), probe, StoreWith(record), auto,
        new FakeGate { IsUnlockScenarioActive = true }, () => true,
        new UnlockActivityState(), new UnlockOutcomeStore(), new ManualTimeProvider());
    var requests = 0;
    auto.AutoUnlockRequested += () => requests++;

    TickUntil(watcher, () => probe.Calls >= 1);
    Assert(handlerDone.Wait(TimeSpan.FromSeconds(5)), "probe handler did not finish");
    for (var i = 0; i < 8; i++)
    {
        Tick(watcher);
        Thread.Yield();
    }

    Assert(requests == 0, "rejected credentials triggered " + requests);
    Assert(probe.Calls == 1, "rejected credentials retried " + probe.Calls);
    Assert(auto.PendingAutoUnlockRequestId is null, "rejected credentials opened a window");
    DisposeWatcher(watcher);
});

Run("watcher-timeout-no-restart", () => {
    var guid = VolumeGuid(530);
    var record = MakeRecord(HexId(530), guid);
    var blocked = new List<TaskCompletionSource<UsbKeyProbeResult>>();
    var probe = new FakeProbe(_ => BlockProbe(blocked));
    var auto = new AutoUnlockState(() => true);
    var time = new ManualTimeProvider();
    var options = new UsbKeyWatcherOptions(
        TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(20), TimeSpan.FromSeconds(10));
    var watcher = NewWatcher(
        new MutableVolumeSource(guid, NewVolumeRoot()), probe, StoreWith(record), auto,
        new FakeGate { IsUnlockScenarioActive = true }, () => true,
        new UnlockActivityState(), new UnlockOutcomeStore(), time, options);
    var requests = 0;
    auto.AutoUnlockRequested += () => requests++;

    TickUntil(watcher, () => BlockedCount(blocked) >= 1);
    time.Advance(TimeSpan.FromMilliseconds(30));
    for (var i = 0; i < 4; i++)
    {
        Tick(watcher);
        Thread.Yield();
    }

    Thread.Sleep(100);
    Assert(probe.Calls == 1, "timed-out probe restarted while in flight " + probe.Calls);

    time.Advance(TimeSpan.FromSeconds(11));
    for (var i = 0; i < 4; i++)
    {
        Tick(watcher);
        Thread.Yield();
    }

    Thread.Sleep(100);
    Assert(probe.Calls == 1, "timed-out probe restarted after retry window " + probe.Calls);
    Assert(requests == 0, "timeout triggered " + requests);

    // A late completion after the retry window must not trigger.
    ReleaseProbesWith(blocked, UsbKeyProbeResult.Matched(record));
    for (var i = 0; i < 4; i++)
    {
        Tick(watcher);
        Thread.Yield();
    }

    Assert(requests == 0, "late completion triggered " + requests);
    Assert(auto.PendingAutoUnlockRequestId is null, "late completion opened a window");
    DisposeWatcher(watcher);
});

Run("watcher-timeout-completes-in-window", () => {
    var guid = VolumeGuid(531);
    var record = MakeRecord(HexId(531), guid);
    var blocked = new List<TaskCompletionSource<UsbKeyProbeResult>>();
    var probe = new FakeProbe(_ => BlockProbe(blocked));
    var auto = new AutoUnlockState(() => true);
    var time = new ManualTimeProvider();
    var options = new UsbKeyWatcherOptions(
        TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(20), TimeSpan.FromSeconds(10));
    var watcher = NewWatcher(
        new MutableVolumeSource(guid, NewVolumeRoot()), probe, StoreWith(record), auto,
        new FakeGate { IsUnlockScenarioActive = true }, () => true,
        new UnlockActivityState(), new UnlockOutcomeStore(), time, options);
    var requests = 0;
    auto.AutoUnlockRequested += () => requests++;

    TickUntil(watcher, () => BlockedCount(blocked) >= 1);
    time.Advance(TimeSpan.FromMilliseconds(30));
    Tick(watcher);
    Assert(probe.Calls == 1, "probe restarted after timeout " + probe.Calls);

    ReleaseProbesWith(blocked, UsbKeyProbeResult.Matched(record));
    TickUntil(watcher, () => requests >= 1);
    Assert(requests == 1, "timed-out probe completing in window did not trigger " + requests);
    auto.TryAcknowledge(auto.PendingAutoUnlockRequestId!.Value);
    DisposeWatcher(watcher);
});

Run("watcher-enumerate-blocked", () => {
    var guid = VolumeGuid(540);
    var record = MakeRecord(HexId(540), guid);
    var source = new MutableVolumeSource(guid, NewVolumeRoot());
    var blocked = new List<TaskCompletionSource<UsbKeyProbeResult>>();
    var probe = new FakeProbe(_ => BlockProbe(blocked));
    var auto = new AutoUnlockState(() => true);
    var options = new UsbKeyWatcherOptions(
        TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(30), TimeSpan.FromSeconds(10));
    var watcher = NewWatcher(
        source, probe, StoreWith(record), auto,
        new FakeGate { IsUnlockScenarioActive = true }, () => true,
        new UnlockActivityState(), new UnlockOutcomeStore(), new ManualTimeProvider(), options);
    var requests = 0;
    auto.AutoUnlockRequested += () => requests++;

    source.EnumerateGate = new ManualResetEventSlim(true);
    try
    {
        var first = Task.Run(() => watcher.TickAsync());
        Assert(first.Wait(TimeSpan.FromSeconds(1)), "first tick blocked on enumerate");
        Assert(source.EnumerateCalls == 1, "enumerate tasks " + source.EnumerateCalls);
        var probeDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < probeDeadline && BlockedCount(blocked) < 1)
        {
            Thread.Sleep(5);
        }

        Assert(BlockedCount(blocked) == 1, "probe did not start during first tick");

        source.EnumerateGate.Reset();
        var second = Task.Run(() => watcher.TickAsync());
        Assert(second.Wait(TimeSpan.FromSeconds(1)), "second tick blocked on enumerate");
        Assert(source.EnumerateCalls == 2, "enumerate tasks accumulated " + source.EnumerateCalls);

        // Probe results keep being processed while the next enumeration is stuck.
        ReleaseProbesWith(blocked, UsbKeyProbeResult.Matched(record));
        var third = Task.Run(() => watcher.TickAsync());
        Assert(third.Wait(TimeSpan.FromSeconds(1)), "third tick blocked on enumerate");
        Assert(source.EnumerateCalls == 2, "enumerate tasks accumulated " + source.EnumerateCalls);
        Assert(requests == 1, "probe result ignored while enumerate blocked " + requests);
    }
    finally
    {
        source.EnumerateGate.Set();
    }

    Tick(watcher);
    DisposeWatcher(watcher);
});

Run("watcher-start-nonblocking", () => {
    var guid = VolumeGuid(550);
    var record = MakeRecord(HexId(550), guid);
    var source = new MutableVolumeSource(guid, NewVolumeRoot());
    var gateEvent = new ManualResetEventSlim(false);
    source.EnumerateGate = gateEvent;
    var probe = new FakeProbe(volume =>
        string.Equals(volume.VolumeGuid, guid, StringComparison.OrdinalIgnoreCase)
            ? UsbKeyProbeResult.Matched(record)
            : UsbKeyProbeResult.Ignored("unknown_key"));
    var notifier = new ManualVolumeChangeNotifier();
    var auto = new AutoUnlockState(() => true);
    var options = FastEventOptions();
    var watcher = NewWatcher(
        source, probe, StoreWith(record), auto,
        new FakeGate { IsUnlockScenarioActive = true }, () => true,
        new UnlockActivityState(), new UnlockOutcomeStore(), new ManualTimeProvider(), options, notifier);
    var requests = 0;
    auto.AutoUnlockRequested += () => requests++;

    var start = Task.Run(() => watcher.Start());
    try
    {
        Assert(start.Wait(TimeSpan.FromSeconds(2)), "Start blocked on seed enumerate");
    }
    finally
    {
        gateEvent.Set();
    }

    try
    {
        WaitUntil(() => source.EnumerateCalls >= 1, "seed enumerate missing");
        Thread.Sleep(150);
        Assert(source.EnumerateCalls == 1, "idle enumerations " + source.EnumerateCalls);
        Assert(requests == 0, "startup volume triggered " + requests);
        Assert(probe.Calls == 0, "startup volume probed " + probe.Calls);

        source.Attach(VolumeGuid(551), NewVolumeRoot());
        notifier.Notify();
        WaitUntil(() => probe.Calls >= 1, "event not processed");
        Thread.Sleep(100);
        Assert(requests == 0, "unexpected trigger after event " + requests);
    }
    finally
    {
        DisposeWatcher(watcher);
    }
});

Run("watcher-seed-failure-conservative", () => {
    var guid = VolumeGuid(560);
    var record = MakeRecord(HexId(560), guid);
    var source = new MutableVolumeSource(guid, NewVolumeRoot()) { FailEnumerations = 1 };
    var probe = new FakeProbe(_ => UsbKeyProbeResult.Matched(record));
    var auto = new AutoUnlockState(() => true);
    var options = FastEventOptions();
    var watcher = NewWatcher(
        source, probe, StoreWith(record), auto,
        new FakeGate { IsUnlockScenarioActive = true }, () => true,
        new UnlockActivityState(), new UnlockOutcomeStore(), new ManualTimeProvider(), options);
    var requests = 0;
    auto.AutoUnlockRequested += () => requests++;

    watcher.Start();
    try
    {
        WaitUntil(() => source.EnumerateCalls >= 2, "seed not retried");
        Thread.Sleep(150);
        Assert(source.EnumerateCalls == 2, "idle enumerations after seed " + source.EnumerateCalls);
        Assert(requests == 0, "volume present during failed seed triggered " + requests);
        Assert(probe.Calls == 0, "volume present during failed seed probed " + probe.Calls);
    }
    finally
    {
        DisposeWatcher(watcher);
    }
});

Run("watcher-event-idle-no-enumerate", () => {
    var guid = VolumeGuid(601);
    var record = MakeRecord(HexId(601), guid);
    var source = new MutableVolumeSource(guid, NewVolumeRoot());
    var notifier = new ManualVolumeChangeNotifier();
    var probe = new FakeProbe(_ => UsbKeyProbeResult.Matched(record));
    var auto = new AutoUnlockState(() => true);
    var watcher = NewWatcher(
        source, probe, StoreWith(record), auto, new FakeGate { IsUnlockScenarioActive = true },
        () => true, new UnlockActivityState(), new UnlockOutcomeStore(), new ManualTimeProvider(),
        FastEventOptions(), notifier);
    watcher.Start();
    try
    {
        WaitUntil(() => source.EnumerateCalls >= 1, "seed enumerate missing");
        Thread.Sleep(250);
        Assert(source.EnumerateCalls == 1, "idle enumerations " + source.EnumerateCalls);
        Assert(probe.Calls == 0, "startup volume probed");
    }
    finally
    {
        DisposeWatcher(watcher);
    }
});

Run("watcher-event-arrival", () => {
    var guidA = VolumeGuid(602);
    var record = MakeRecord(HexId(602), guidA);
    var source = new MutableVolumeSource(guidA, NewVolumeRoot());
    source.Detach();
    var notifier = new ManualVolumeChangeNotifier();
    var probe = new FakeProbe(_ => UsbKeyProbeResult.Matched(record));
    var auto = new AutoUnlockState(() => true);
    var watcher = NewWatcher(
        source, probe, StoreWith(record), auto, new FakeGate { IsUnlockScenarioActive = true },
        () => true, new UnlockActivityState(), new UnlockOutcomeStore(), new ManualTimeProvider(),
        FastEventOptions(), notifier);
    var requests = 0;
    auto.AutoUnlockRequested += () => requests++;
    watcher.Start();
    try
    {
        WaitUntil(() => source.EnumerateCalls >= 1, "seed enumerate missing");
        Thread.Sleep(150);
        Assert(source.EnumerateCalls == 1, "idle enumerations before event " + source.EnumerateCalls);
        source.Attach(guidA, NewVolumeRoot());
        notifier.Notify();
        WaitUntil(() => requests >= 1, "event arrival did not trigger");
        Assert(requests == 1, "requests " + requests);
        var settled = source.EnumerateCalls;
        Thread.Sleep(250);
        Assert(source.EnumerateCalls == settled, "enumerated without new event " + source.EnumerateCalls);
    }
    finally
    {
        DisposeWatcher(watcher);
    }
});

Run("watcher-event-arrival-settle", () => {
    var guid = VolumeGuid(603);
    var record = MakeRecord(HexId(603), guid);
    var source = new MutableVolumeSource(guid, NewVolumeRoot());
    source.Detach();
    var notifier = new ManualVolumeChangeNotifier();
    var probe = new FakeProbe(_ => UsbKeyProbeResult.Matched(record));
    var auto = new AutoUnlockState(() => true);
    var options = FastEventOptions(settle: new[]
    {
        TimeSpan.FromMilliseconds(80), TimeSpan.FromMilliseconds(80), TimeSpan.FromMilliseconds(80),
        TimeSpan.FromMilliseconds(80), TimeSpan.FromMilliseconds(80), TimeSpan.FromMilliseconds(80)
    });
    var watcher = NewWatcher(
        source, probe, StoreWith(record), auto, new FakeGate { IsUnlockScenarioActive = true },
        () => true, new UnlockActivityState(), new UnlockOutcomeStore(), new ManualTimeProvider(),
        options, notifier);
    var requests = 0;
    auto.AutoUnlockRequested += () => requests++;
    watcher.Start();
    try
    {
        WaitUntil(() => source.EnumerateCalls >= 1, "seed enumerate missing");
        notifier.Notify();
        Thread.Sleep(30);
        source.Attach(guid, NewVolumeRoot());
        WaitUntil(() => requests >= 1, "late volume not caught by settle ticks");
        Assert(requests == 1, "requests " + requests);
    }
    finally
    {
        DisposeWatcher(watcher);
    }
});

Run("watcher-event-transient-retry", () => {
    var guid = VolumeGuid(605);
    var record = MakeRecord(HexId(605), guid);
    var source = new MutableVolumeSource(guid, NewVolumeRoot());
    source.Detach();
    var notifier = new ManualVolumeChangeNotifier();
    var calls = 0;
    var probe = new FakeProbe(_ => Interlocked.Increment(ref calls) == 1
        ? UsbKeyProbeResult.Transient("read_error")
        : UsbKeyProbeResult.Matched(record));
    var auto = new AutoUnlockState(() => true);
    var watcher = NewWatcher(
        source, probe, StoreWith(record), auto, new FakeGate { IsUnlockScenarioActive = true },
        () => true, new UnlockActivityState(), new UnlockOutcomeStore(), new ManualTimeProvider(),
        FastEventOptions(), notifier);
    var requests = 0;
    auto.AutoUnlockRequested += () => requests++;
    watcher.Start();
    try
    {
        WaitUntil(() => source.EnumerateCalls >= 1, "seed enumerate missing");
        source.Attach(guid, NewVolumeRoot());
        notifier.Notify();
        WaitUntil(() => requests >= 1, "transient retry in event loop did not trigger");
        Assert(requests == 1, "requests " + requests);
        Assert(probe.Calls >= 2, "transient not retried " + probe.Calls);
    }
    finally
    {
        DisposeWatcher(watcher);
    }
});

Run("watcher-event-removal-replug", () => {
    var guid = VolumeGuid(604);
    var record = MakeRecord(HexId(604), guid);
    var source = new MutableVolumeSource(guid, NewVolumeRoot());
    source.Detach();
    var notifier = new ManualVolumeChangeNotifier();
    var probe = new FakeProbe(_ => UsbKeyProbeResult.Matched(record));
    var auto = new AutoUnlockState(() => true);
    var watcher = NewWatcher(
        source, probe, StoreWith(record), auto, new FakeGate { IsUnlockScenarioActive = true },
        () => true, new UnlockActivityState(), new UnlockOutcomeStore(), new ManualTimeProvider(),
        FastEventOptions(), notifier);
    var requests = 0;
    auto.AutoUnlockRequested += () => requests++;
    watcher.Start();
    try
    {
        WaitUntil(() => source.EnumerateCalls >= 1, "seed enumerate missing");
        source.Attach(guid, NewVolumeRoot());
        notifier.Notify();
        WaitUntil(() => requests >= 1, "first insertion " + requests);
        auto.TryAcknowledge(auto.PendingAutoUnlockRequestId!.Value);

        source.Detach();
        notifier.Notify();
        Thread.Sleep(300);
        source.Attach(guid, NewVolumeRoot());
        notifier.Notify();
        WaitUntil(() => requests >= 2, "replug after removal " + requests);
        Assert(requests == 2, "requests " + requests);
    }
    finally
    {
        DisposeWatcher(watcher);
    }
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

string NewVolumeRoot()
{
    var path = Path.Combine(root, $"volume-{volumeCounter++}");
    Directory.CreateDirectory(path);
    return path;
}

string TokenPathFor(string volumeRoot) => Path.Combine(volumeRoot, "BandKey", "usb-key.json");

void WriteRawAt(string volumeRoot, byte[] bytes)
{
    var path = TokenPathFor(volumeRoot);
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllBytes(path, bytes);
}

void WriteTokenAt(string volumeRoot, string json) => WriteRawAt(volumeRoot, Encoding.UTF8.GetBytes(json));

(string VolumeRoot, FakeVolumeSource Source, UsbKeyStore Store, UsbKeyEnrollment Enrollment) NewEnrollment(
    int guidSeed,
    string? diskSerial = "TESTDISK0001",
    uint volumeSerial = 0x12345678,
    string volumeLabel = "BANDKEY-TEST")
{
    var volumeRoot = NewVolumeRoot();
    var source = new FakeVolumeSource(volumeRoot, VolumeGuid(guidSeed), volumeSerial, volumeLabel, diskSerial);
    var store = new UsbKeyStore(NewStorePath());
    WriteTokenAt(volumeRoot, ValidJson());
    return (volumeRoot, source, store, new UsbKeyEnrollment(source, store));
}

UsbKeyStore StoreWith(params UsbKeyRecord[] records)
{
    var store = new UsbKeyStore(NewStorePath());
    foreach (var record in records)
    {
        store.AddOrReplace(record, out _);
    }

    return store;
}

UsbKeyWatcher NewWatcher(
    IUsbVolumeSource source,
    IUsbKeyProbe probe,
    UsbKeyStore store,
    AutoUnlockState auto,
    IUnlockScenarioGate gate,
    Func<bool> credentialsUsable,
    UnlockActivityState activity,
    UnlockOutcomeStore outcomes,
    ManualTimeProvider time,
    UsbKeyWatcherOptions? options = null,
    IUsbVolumeChangeNotifier? notifier = null)
{
    return new UsbKeyWatcher(
        source,
        probe,
        store,
        auto,
        gate,
        credentialsUsable,
        activity,
        outcomes,
        notifier ?? new ManualVolumeChangeNotifier(),
        options ?? new UsbKeyWatcherOptions(
            TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10)),
        time);
}

void Tick(UsbKeyWatcher watcher) =>
    watcher.TickAsync().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();

UsbKeyWatcherOptions FastEventOptions(TimeSpan[]? settle = null) =>
    new(TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(10))
    {
        EventDebounce = TimeSpan.FromMilliseconds(10),
        SettleDelays = settle ?? new[] { TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(20) }
    };

void WaitUntil(Func<bool> done, string detail, int timeoutMs = 5000)
{
    var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
    while (DateTime.UtcNow < deadline)
    {
        if (done())
        {
            return;
        }

        Thread.Sleep(10);
    }

    throw new Exception(detail);
}

void TickUntil(UsbKeyWatcher watcher, Func<bool> done, int max = 300)
{
    for (var i = 0; i < max && !done(); i++)
    {
        Tick(watcher);
        Thread.Yield();
    }
}

void DisposeWatcher(UsbKeyWatcher watcher) =>
    watcher.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();

void ReleaseProbes(List<TaskCompletionSource<UsbKeyProbeResult>> blocked)
{
    ReleaseProbesWith(blocked, UsbKeyProbeResult.Transient("released"));
}

void ReleaseProbesWith(
    List<TaskCompletionSource<UsbKeyProbeResult>> blocked,
    UsbKeyProbeResult result)
{
    lock (blocked)
    {
        foreach (var gate in blocked)
        {
            gate.TrySetResult(result);
        }
    }
}

UsbKeyProbeResult BlockProbe(List<TaskCompletionSource<UsbKeyProbeResult>> blocked)
{
    var gate = new TaskCompletionSource<UsbKeyProbeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
    lock (blocked)
    {
        blocked.Add(gate);
    }

    return gate.Task.GetAwaiter().GetResult();
}

int BlockedCount(List<TaskCompletionSource<UsbKeyProbeResult>> blocked)
{
    lock (blocked)
    {
        return blocked.Count;
    }
}

sealed class ManualVolumeChangeNotifier : IUsbVolumeChangeNotifier
{
    private readonly Channel<bool> _changes = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { SingleReader = true, FullMode = BoundedChannelFullMode.DropWrite });

    public void Notify() => _changes.Writer.TryWrite(true);

    public Task WaitForChangeAsync(CancellationToken cancellationToken)
        => _changes.Reader.ReadAsync(cancellationToken).AsTask();

    public void Dispose() => _changes.Writer.TryComplete();
}

sealed class FakeVolumeSource : IUsbVolumeSource
{
    private readonly UsbVolume _volume;

    public FakeVolumeSource(string rootPath, string volumeGuid, uint volumeSerial, string volumeLabel, string? diskSerial)
    {
        var fullPath = Path.GetFullPath(rootPath);
        var normalized = Path.EndsInDirectorySeparator(fullPath)
            ? fullPath
            : fullPath + Path.DirectorySeparatorChar;
        _volume = new UsbVolume(normalized, volumeGuid);
        VolumeSerial = volumeSerial;
        VolumeLabel = volumeLabel;
        DiskSerial = diskSerial;
    }

    public uint VolumeSerial { get; set; }
    public string VolumeLabel { get; set; }
    public string? DiskSerial { get; set; }
    public bool ThrowOnDescribe { get; set; }
    public bool ThrowWin32OnDescribe { get; set; }
    public UsbVolume Volume => _volume;
    public string RootPath => _volume.RootPath;
    public string VolumeGuid => _volume.VolumeGuid;

    public IReadOnlyList<UsbVolume> Enumerate() => new[] { _volume };

    public UsbVolume? FindByRoot(string driveRoot)
    {
        if (string.IsNullOrWhiteSpace(driveRoot))
        {
            return null;
        }

        try
        {
            var fullPath = Path.GetFullPath(driveRoot);
            var normalized = Path.EndsInDirectorySeparator(fullPath)
                ? fullPath
                : fullPath + Path.DirectorySeparatorChar;
            return string.Equals(normalized, _volume.RootPath, StringComparison.OrdinalIgnoreCase)
                ? _volume
                : null;
        }
        catch
        {
            return null;
        }
    }

    public UsbVolumeDetails Describe(UsbVolume volume)
    {
        if (ThrowOnDescribe)
        {
            throw new IOException("fake describe failure");
        }

        if (ThrowWin32OnDescribe)
        {
            throw new Win32Exception(1117, "fake device io failure");
        }

        return new UsbVolumeDetails(volume, VolumeSerial, VolumeLabel, DiskSerial);
    }
}

sealed class ManualTimeProvider : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 8, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan delta) => _now = _now.Add(delta);
}

sealed class FakeGate : IUnlockScenarioGate
{
    public bool IsUnlockScenarioActive { get; set; }
}

sealed class FakeProbe : IUsbKeyProbe
{
    private readonly Func<UsbVolume, UsbKeyProbeResult> _handler;
    private int _calls;

    public FakeProbe(Func<UsbVolume, UsbKeyProbeResult> handler) => _handler = handler;

    public int Calls => Volatile.Read(ref _calls);

    public UsbKeyProbeResult Probe(UsbVolume volume)
    {
        Interlocked.Increment(ref _calls);
        return _handler(volume);
    }
}

sealed class MutableVolumeSource : IUsbVolumeSource
{
    private readonly object _gate = new();
    private readonly List<UsbVolume> _volumes = new();
    private int _enumerateCalls;
    private int _failEnumerations;

    public MutableVolumeSource(string volumeGuid, string rootPath) => Attach(volumeGuid, rootPath);

    public ManualResetEventSlim? EnumerateGate { get; set; }

    public int EnumerateCalls => Volatile.Read(ref _enumerateCalls);

    public int FailEnumerations
    {
        get => Volatile.Read(ref _failEnumerations);
        set => Volatile.Write(ref _failEnumerations, value);
    }

    public IReadOnlyList<UsbVolume> Enumerate()
    {
        Interlocked.Increment(ref _enumerateCalls);
        EnumerateGate?.Wait();
        if (Volatile.Read(ref _failEnumerations) > 0)
        {
            Interlocked.Decrement(ref _failEnumerations);
            throw new IOException("fake enumerate failure");
        }

        lock (_gate)
        {
            return _volumes.ToList();
        }
    }

    public UsbVolume? FindByRoot(string driveRoot)
    {
        if (string.IsNullOrWhiteSpace(driveRoot))
        {
            return null;
        }

        try
        {
            var normalized = NormalizeRoot(driveRoot);
            lock (_gate)
            {
                return _volumes.FirstOrDefault(volume =>
                    string.Equals(volume.RootPath, normalized, StringComparison.OrdinalIgnoreCase));
            }
        }
        catch
        {
            return null;
        }
    }

    public UsbVolumeDetails Describe(UsbVolume volume) =>
        new(volume, 0x12345678, "BANDKEY-TEST", "TESTDISK0001");

    public void Attach(string volumeGuid, string rootPath)
    {
        lock (_gate)
        {
            _volumes.Add(new UsbVolume(NormalizeRoot(rootPath), volumeGuid));
        }
    }

    public void Detach()
    {
        lock (_gate)
        {
            _volumes.Clear();
        }
    }

    public void SetGuid(string volumeGuid)
    {
        lock (_gate)
        {
            if (_volumes.Count > 0)
            {
                _volumes[0] = _volumes[0] with { VolumeGuid = volumeGuid };
            }
        }
    }

    private static string NormalizeRoot(string path)
    {
        var fullPath = Path.GetFullPath(path);
        return Path.EndsInDirectorySeparator(fullPath)
            ? fullPath
            : fullPath + Path.DirectorySeparatorChar;
    }
}
