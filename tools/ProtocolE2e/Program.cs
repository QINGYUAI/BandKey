using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

static void Assert(bool condition, string message)
{
    if (!condition)
    {
        throw new Exception("ASSERT: " + message);
    }
}

static async Task<JsonElement> Exchange(ClientWebSocket socket, object request)
{
    var json = JsonSerializer.Serialize(request);
    var send = Encoding.UTF8.GetBytes(json);
    await socket.SendAsync(send, WebSocketMessageType.Text, true, CancellationToken.None);

    var buffer = new byte[65536];
    using var stream = new MemoryStream();
    WebSocketReceiveResult result;
    do
    {
        result = await socket.ReceiveAsync(buffer, CancellationToken.None);
        stream.Write(buffer, 0, result.Count);
    }
    while (!result.EndOfMessage);

    using var document = JsonDocument.Parse(stream.ToArray());
    return document.RootElement.Clone();
}

static ECDsa NewKey() => ECDsa.Create(ECCurve.NamedCurves.nistP256);

static string Spki(ECDsa key) => Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());

static string Fingerprint(string publicKeySpki)
{
    var hash = SHA256.HashData(Convert.FromBase64String(publicKeySpki));
    var shortHash = Convert.ToHexString(hash.AsSpan(0, 8));
    return string.Join(
        "-",
        Enumerable.Range(0, 4)
            .Select(index => shortHash.Substring(index * 4, 4)));
}

static void VerifyServerSignature(
    string publicKeySpki,
    string transcript,
    string signatureBase64)
{
    using var key = ECDsa.Create();
    key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeySpki), out _);
    Assert(
        key.VerifyData(
            Encoding.UTF8.GetBytes(transcript),
            Convert.FromBase64String(signatureBase64),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.Rfc3279DerSequence),
        "server identity signature verified");
}

static string SignRevoke(ECDsa key, string deviceId, string nonce)
{
    var data = $"revoke:{deviceId}:{nonce}";
    return Convert.ToBase64String(key.SignData(
        Encoding.UTF8.GetBytes(data),
        HashAlgorithmName.SHA256,
        DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
}

using var socket = new ClientWebSocket();
await socket.ConnectAsync(new Uri("ws://127.0.0.1:23299/bandkey"), CancellationToken.None);
using var http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:23299") };
using (var openPairing = await http.PostAsync(
           "/pairing/open",
           new StringContent("{}", Encoding.UTF8, "application/json")))
{
    openPairing.EnsureSuccessStatusCode();
}

async Task<string> Pair(ECDsa key)
{
    var clientNonce = Convert.ToHexString(
        RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    var clientPublicKey = Spki(key);
    var challenge = await Exchange(socket, new
    {
        type = "pair_request",
        payload = new
        {
            deviceName = "E2E手机",
            devicePublicKey = clientPublicKey,
            clientNonce,
            installId = "install-e2e"
        }
    });
    Assert(challenge.GetProperty("type").GetString() == "pair_challenge", "pair challenge");
    var challengePayload = challenge.GetProperty("payload");
    var pairingId = challengePayload.GetProperty("pairingId").GetString();
    Assert(!string.IsNullOrWhiteSpace(pairingId), "pairingId returned");
    var serverPublicKey = challengePayload.GetProperty("serverPublicKey").GetString();
    var serverFingerprint = challengePayload.GetProperty("serverFingerprint").GetString();
    Assert(!string.IsNullOrWhiteSpace(serverPublicKey), "server public key returned");
    Assert(Fingerprint(serverPublicKey!) == serverFingerprint, "server fingerprint matches");
    VerifyServerSignature(
        serverPublicKey!,
        string.Join(
            "\n",
            "bandkey-pair-challenge-v1",
            pairingId,
            clientNonce,
            clientPublicKey,
            serverPublicKey),
        challengePayload.GetProperty("serverSignature").GetString()!);

    var confirm = await Exchange(socket, new
    {
        type = "pair_confirm",
        payload = new { pairingId, pin = "123456" }
    });
    Assert(confirm.GetProperty("type").GetString() == "pair_success", "pair success");
    var successPayload = confirm.GetProperty("payload");
    var deviceId = successPayload.GetProperty("deviceId").GetString()!;
    VerifyServerSignature(
        serverPublicKey!,
        string.Join(
            "\n",
            "bandkey-pair-success-v1",
            pairingId,
            clientNonce,
            deviceId),
        successPayload.GetProperty("serverSignature").GetString()!);
    return deviceId;
}

using (var oldClientKey = NewKey())
{
    var upgradeRequired = await Exchange(socket, new
    {
        type = "pair_request",
        payload = new
        {
            deviceName = "旧版客户端",
            devicePublicKey = Spki(oldClientKey)
        }
    });
    Assert(
        upgradeRequired.GetProperty("payload").GetProperty("code").GetString()
        == "pairing_upgrade_required",
        "pairing without client nonce rejected");
}

using var firstKey = NewKey();
var firstDeviceId = await Pair(firstKey);
using var secondKey = NewKey();
var secondDeviceId = await Pair(secondKey);
Assert(firstDeviceId == secondDeviceId, "same install rotates same device id");

var devicesAfterRotate = await http.GetFromJsonAsync<JsonElement>("/devices");
Assert(devicesAfterRotate.GetArrayLength() == 1, "rotation keeps one authorization record");
var record = devicesAfterRotate[0];
Assert(record.GetProperty("deviceId").GetString() == secondDeviceId, "record device id matches");
Assert(record.GetProperty("installIdBound").GetBoolean(), "record is bound to install id");

var status = await Exchange(socket, new
{
    type = "status",
    payload = new { deviceId = secondDeviceId }
});
Assert(status.GetProperty("payload").GetProperty("paired").GetBoolean(), "record is paired before revoke");

var oldNonce = "old-ticket-0123456789";
var oldTicket = await Exchange(socket, new
{
    type = "device_revoke",
    payload = new
    {
        deviceId = secondDeviceId,
        nonce = oldNonce,
        signature = SignRevoke(firstKey, secondDeviceId, oldNonce)
    }
});
Assert(oldTicket.GetProperty("type").GetString() == "error", "old key cannot revoke rotated record");
Assert(oldTicket.GetProperty("payload").GetProperty("code").GetString() == "bad_signature",
    "old key gets bad_signature");

var nonce = "new-ticket-0123456789";
var revoke = await Exchange(socket, new
{
    type = "device_revoke",
    payload = new
    {
        deviceId = secondDeviceId,
        nonce,
        signature = SignRevoke(secondKey, secondDeviceId, nonce)
    }
});
Assert(revoke.GetProperty("type").GetString() == "device_revoke_result", "revoke result type");
Assert(revoke.GetProperty("payload").GetProperty("removed").GetBoolean(), "record removed");

var devicesAfterRevoke = await http.GetFromJsonAsync<JsonElement>("/devices");
Assert(devicesAfterRevoke.GetArrayLength() == 0, "revoke leaves no authorization record");
var statusAfter = await Exchange(socket, new
{
    type = "status",
    payload = new { deviceId = secondDeviceId }
});
Assert(!statusAfter.GetProperty("payload").GetProperty("paired").GetBoolean(), "record no longer paired");
Assert(statusAfter.GetProperty("payload").GetProperty("revoked").GetBoolean(), "record is revoked");

Console.WriteLine(JsonSerializer.Serialize(new
{
    deviceId = secondDeviceId,
    rotationKeptOneRecord = true,
    oldKeyRejected = true,
    revokeVerified = true,
    revoked = true
}, new JsonSerializerOptions { WriteIndented = true }));
