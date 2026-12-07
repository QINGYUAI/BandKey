using System.Security.Cryptography;
using System.Text;
using BandKeyService;

const string s_keyId = "0123456789abcdef0123456789abcdef";
var s_secret = Enumerable.Repeat((byte)0x01, 32).ToArray();
var s_expectedHash = Convert.ToHexStringLower(SHA256.HashData(s_secret));

var root = Path.Combine(Path.GetTempPath(), "bandkey-usbkey-probe-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var fileCounter = 0;
var failures = 0;

Run("token-valid", () => {
    var path = WriteToken(ValidJson());
    Assert(UsbKeyToken.TryRead(path, out var token, out var error), error);
    Assert(token!.KeyId == s_keyId, "keyId");
    Assert(token.SecretHash == s_expectedHash, "hash");
    Assert(token.Secret.SequenceEqual(s_secret), "secret");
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
    Assert(UsbKeyToken.HashEquals(s_expectedHash, s_expectedHash), "equal");
    Assert(!UsbKeyToken.HashEquals(s_expectedHash, new string('0', 64)), "different");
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

string ValidJson(int version = 1, string keyId = s_keyId, byte[]? secret = null)
{
    var encoded = Convert.ToBase64String(secret ?? s_secret).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    return $"{{\"v\":{version},\"type\":\"bandkey-usb-key\",\"keyId\":\"{keyId}\",\"secret\":\"{encoded}\"}}";
}

string WriteToken(string json) => WriteRaw(Encoding.UTF8.GetBytes(json));

string WriteRaw(byte[] bytes)
{
    var path = Path.Combine(root, $"token-{fileCounter++}.json");
    File.WriteAllBytes(path, bytes);
    return path;
}
