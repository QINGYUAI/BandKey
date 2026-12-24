using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using BandKeyService;
using Microsoft.Extensions.Hosting;

var options = CommandLine.Parse(args);

var dataDir = Path.GetDirectoryName(Path.GetFullPath(options.ConfigFile)) ?? "";
ServiceLog.Initialize(dataDir);

try
{
    DataDirectorySecurity.EnsureProtected(dataDir, options.DevMode);
    ServiceLog.Write("[security] data directory ACL verified");
}
catch (Exception ex)
{
    ServiceLog.Write($"[security] data directory ACL check failed: {ex.Message}");
    throw;
}

using var serverIdentity = ServerIdentity.LoadOrCreate(dataDir);
DataDirectorySecurity.EnsureProtected(dataDir, options.DevMode);
ServiceLog.Write($"[security] server identity fingerprint: {serverIdentity.Fingerprint}");

var store = new DeviceStore(options.ConfigFile);
store.Load();

var usbKeys = new UsbKeyStore(Path.Combine(dataDir, "usb-keys.json"));
usbKeys.Load();
var syntheticUsb = options.DevMode && !string.IsNullOrWhiteSpace(options.UsbTestRoot);
IUsbVolumeSource volumes = syntheticUsb
    ? new TestUsbVolumeSource(options.UsbTestRoot!)
    : new WindowsUsbVolumeSource();
var enrollment = new UsbKeyEnrollment(volumes, usbKeys);

var legacyPinFile = Path.Combine(dataDir, "last_pairing_pin.txt");
try
{
    File.Delete(legacyPinFile);
}
catch
{
    // 旧版展示文件清理失败不影响启动
}

var pairing = new PairingManager(options.PairPin, serverIdentity);
var verifier = new UnlockVerifier(store, Path.Combine(dataDir, "nonces.json"));
var credentials = new CredentialStore(dataDir);
var autoUnlock = new AutoUnlockState(() =>
    (store.Devices.Count > 0 || usbKeys.Count > 0)
    && (options.DevMode || credentials.IsUsable));
var activity = new UnlockActivityState();
var outcomes = new UnlockOutcomeStore(Path.Combine(dataDir, "outcomes"));
outcomes.ClearJournal();
var pipes = new PipeServer(
    store,
    pairing,
    autoUnlock,
    credentials,
    activity,
    outcomes,
    usbKeys,
    enrollment,
    volumes,
    options.DevMode,
    options.PipeSuffix);
var router = new RouterContext(
    store,
    pairing,
    verifier,
    autoUnlock,
    pipes,
    credentials,
    activity,
    outcomes,
    options.DevMode,
    serverIdentity);
pipes.SetRpcHandler(text => MessageRouter.Handle(text, router, "tray"));
var lan = new LanListener(router, options.LanTcpPort, options.LanUdpPort);
pipes.SetLanListener(lan);
IUsbVolumeChangeNotifier volumeNotifier;
if (syntheticUsb)
{
    volumeNotifier = new SilentUsbVolumeChangeNotifier();
}
else
{
    try
    {
        volumeNotifier = new WindowsUsbVolumeChangeNotifier();
    }
    catch (Exception ex)
    {
        ServiceLog.Write($"[usb] volume notification unavailable, falling back to polling: {ex.Message}");
        volumeNotifier = new PollingUsbVolumeChangeNotifier(TimeSpan.FromSeconds(2));
    }
}

// 开发模式放宽凭据检查，保持与 AutoUnlockState 的 baseReady 一致。
var watcher = new UsbKeyWatcher(
    volumes,
    enrollment,
    usbKeys,
    autoUnlock,
    pipes,
    () => options.DevMode || credentials.IsUsable,
    activity,
    outcomes,
    volumeNotifier);
watcher.Start();
pipes.SetUsbWatcher(watcher);
pipes.Start();
lan.Start();

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = Array.Empty<string>(),
    ContentRootPath = AppContext.BaseDirectory
});
builder.Services.AddWindowsService(serviceOptions => serviceOptions.ServiceName = "BandKeyService");
builder.WebHost.UseUrls(options.Urls);
var app = builder.Build();

app.Lifetime.ApplicationStopping.Register(() =>
{
    try
    {
        watcher.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
    catch
    {
        // 停止阶段不阻塞服务退出
    }

    try
    {
        pipes.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
    catch
    {
        // 停止阶段不阻塞服务退出
    }

    try
    {
        lan.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
    catch
    {
        // 停止阶段不阻塞服务退出
    }
});

app.UseWebSockets();

app.MapGet("/health", () => Results.Text("ok"));
using var webSocketSlots = new SemaphoreSlim(
    NetworkGuard.MaxWebSocketConnections,
    NetworkGuard.MaxWebSocketConnections);
var webSocketSourceSlots = new PerSourceConnectionLimiter(
    NetworkGuard.MaxConnectionsPerSource);

// 生产环境不暴露 HTTP 管理接口；开发模式保留，便于本地回归测试。
if (options.DevMode)
{
    MapDevelopmentEndpoints(app, store, pairing, pipes, credentials, autoUnlock, activity, lan);
}

app.Map("/bandkey", async context =>
{
    if (!NetworkAddressUtil.IsPrivateOrLoopback(context.Connection.RemoteIpAddress))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsync("private network required");
        return;
    }

    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = 400;
        await context.Response.WriteAsync("WebSocket required");
        return;
    }

    if (!await webSocketSlots.WaitAsync(0, context.RequestAborted))
    {
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        await context.Response.WriteAsync("too many connections");
        return;
    }

    var sourceKey = NetworkAddressUtil.NormalizeSourceKey(context.Connection.RemoteIpAddress);
    if (!webSocketSourceSlots.TryAcquire(sourceKey))
    {
        webSocketSlots.Release();
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        await context.Response.WriteAsync("too many connections from this source");
        return;
    }

    try
    {
        using var ws = await context.WebSockets.AcceptWebSocketAsync();
        var buffer = new byte[8192];

        while (ws.State == WebSocketState.Open && !context.RequestAborted.IsCancellationRequested)
        {
            using var ms = new MemoryStream();
            WebSocketReceiveResult result;
            var messageTooLarge = false;
            using var receiveTimeout = CancellationTokenSource.CreateLinkedTokenSource(
                context.RequestAborted);
            receiveTimeout.CancelAfter(NetworkGuard.ClientIdleTimeout);
            try
            {
                do
                {
                    result = await ws.ReceiveAsync(
                        new ArraySegment<byte>(buffer),
                        receiveTimeout.Token);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        break;
                    }

                    if (ms.Length + result.Count > NetworkGuard.MaxProtocolBytes)
                    {
                        messageTooLarge = true;
                        break;
                    }

                    ms.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);
            }
            catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested)
            {
                ServiceLog.Write($"[websocket] idle client disconnected: {sourceKey}");
                break;
            }

            if (result.MessageType == WebSocketMessageType.Close)
            {
                break;
            }

            if (messageTooLarge)
            {
                await ws.CloseOutputAsync(
                    WebSocketCloseStatus.MessageTooBig,
                    "message too large",
                    CancellationToken.None);
                break;
            }

            if (result.MessageType != WebSocketMessageType.Text)
            {
                await ws.CloseOutputAsync(
                    WebSocketCloseStatus.InvalidMessageType,
                    "text messages only",
                    CancellationToken.None);
                break;
            }

            var text = Encoding.UTF8.GetString(ms.ToArray());
            var reply = MessageRouter.Handle(text, router, sourceKey);
            var bytes = Encoding.UTF8.GetBytes(reply);
            using var sendTimeout = CancellationTokenSource.CreateLinkedTokenSource(
                context.RequestAborted);
            sendTimeout.CancelAfter(NetworkGuard.ResponseWriteTimeout);
            await ws.SendAsync(
                new ArraySegment<byte>(bytes),
                WebSocketMessageType.Text,
                true,
                sendTimeout.Token);
        }
    }
    catch (OperationCanceledException)
    {
        // 客户端断开或服务停止
    }
    finally
    {
        webSocketSourceSlots.Release(sourceKey);
        webSocketSlots.Release();
    }
});

ServiceLog.Write($"BandKeyService listening on {options.Urls}");
if (options.DevMode)
{
    ServiceLog.Write("[dev] credential and credential-provider checks are relaxed");
}

app.Run();

static void MapDevelopmentEndpoints(
    WebApplication app,
    DeviceStore store,
    PairingManager pairing,
    PipeServer pipes,
    CredentialStore credentials,
    AutoUnlockState autoUnlock,
    UnlockActivityState activity,
    LanListener lan)
{
    app.MapGet("/status", (HttpContext context) =>
    {
        if (!IsLoopback(context))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        var recent = activity.Snapshot();
        return Results.Json(new
        {
            ready = autoUnlock.UnlockReady,
            credentialSet = credentials.IsUsable,
            credentialRejected = autoUnlock.CredentialRejected,
            pairedCount = store.Devices.Count,
            usbKeyCount = pipes.UsbKeyCount,
            credentialProviderConnected = pipes.IsCredentialProviderConnected,
            pcName = Environment.MachineName,
            serverVersion = typeof(MessageTypes).Assembly.GetName().Version?.ToString(3) ?? "0.0.0",
            protocolVersion = MessageTypes.ProtocolVersion,
            isLocked = pipes.IsUnlockScenarioActive,
            lanTcpListening = lan.TcpListening,
            lanUdpListening = lan.UdpListening,
            lanTcpPort = lan.TcpPort,
            lanUdpPort = lan.UdpPort,
            lastUnlockMethod = recent.LastUnlockMethod,
            nfcKeyHint = recent.NfcKeyHint,
            nfcLastUsedAt = recent.NfcLastUsedAt,
            devMode = true
        });
    });

    app.MapGet("/pairing", (HttpContext context) =>
    {
        if (!IsLoopback(context))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        var info = pairing.Current();
        return info is null ? Results.NoContent() : Results.Json(info);
    });

    app.MapPost("/pairing/open", (HttpContext context) =>
    {
        if (!IsLoopback(context))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        var result = pairing.OpenWindow();
        return Results.Json(new
        {
            ok = result.Ok,
            expiresAt = result.ExpiresAt,
            error = result.Error
        }, statusCode: result.Ok ? StatusCodes.Status200OK : StatusCodes.Status429TooManyRequests);
    });

    app.MapPost("/pairing/close", (HttpContext context) =>
    {
        if (!IsLoopback(context))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        pairing.CloseWindow();
        return Results.Ok(new { ok = true });
    });

    app.MapGet("/devices", (HttpContext context) => IsLoopback(context)
        ? Results.Json(store.Devices.Select(d => new
        {
            d.DeviceId,
            d.Name,
            d.CreatedAt,
            d.LastPairedAt,
            installIdBound = !string.IsNullOrWhiteSpace(d.InstallId)
        }))
        : Results.StatusCode(StatusCodes.Status403Forbidden));

    app.MapDelete("/devices/{id}", (string id, HttpContext context) =>
    {
        if (!IsLoopback(context))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        var removed = store.Remove(id);
        if (removed)
        {
            autoUnlock.NotifyBaseStateChanged();
        }

        return removed ? Results.Ok(new { ok = true }) : Results.NotFound(new { ok = false });
    });

    app.MapPost("/credential", async (HttpContext context) =>
    {
        if (!IsLoopback(context))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        try
        {
            using var document = await JsonDocument.ParseAsync(context.Request.Body);
            var username = document.RootElement.TryGetProperty("username", out var userElement)
                ? userElement.GetString()
                : null;
            var password = document.RootElement.TryGetProperty("password", out var passElement)
                ? passElement.GetString()
                : null;
            var explicitDomain = document.RootElement.TryGetProperty("domain", out var domainElement)
                ? domainElement.GetString() ?? ""
                : "";

            if (string.IsNullOrWhiteSpace(username) || password is null)
            {
                return Results.BadRequest(new
                {
                    ok = false,
                    code = "invalid_request",
                    message = "用户名或密码为空"
                });
            }

            var (accountDomain, accountUser) = WindowsIdentityUtil.SplitAccount(username);
            if (!string.IsNullOrWhiteSpace(explicitDomain))
            {
                accountDomain = explicitDomain.Trim();
            }

            var saveResult = credentials.SaveVerified(accountDomain, accountUser, password);
            if (saveResult != CredentialSaveResult.Saved)
            {
                return Results.Json(new
                {
                    ok = false,
                    code = saveResult.ToString(),
                    message = saveResult == CredentialSaveResult.WriteFailed
                        ? "凭据文件写入失败，请检查 C:\\ProgramData\\BandKey 权限"
                        : "凭据信息无效"
                }, statusCode: StatusCodes.Status400BadRequest);
            }

            autoUnlock.ClearPasswordFailure();
            autoUnlock.NotifyBaseStateChanged();
            pipes.BroadcastReady();
            return Results.Ok(new { ok = true });
        }
        catch (Exception ex)
        {
            return Results.Json(new { ok = false, code = "internal", message = ex.Message },
                statusCode: StatusCodes.Status500InternalServerError);
        }
    });
}

static bool IsLoopback(HttpContext context)
{
    var remote = context.Connection.RemoteIpAddress;
    return remote is null || System.Net.IPAddress.IsLoopback(remote);
}
