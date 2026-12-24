using System.Security.Cryptography;
using System.Text.Json;

namespace BandKeyService;

public static class MessageRouter
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static string Handle(string json, RouterContext context, string? sourceKey = null)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Error("bad_request", "根节点必须是 JSON 对象");
            }

            var type = root.TryGetProperty("type", out var typeElement) ? typeElement.GetString() ?? "" : "";
            var payload = root.TryGetProperty("payload", out var payloadElement) ? payloadElement : default;

            switch (type)
            {
                case MessageTypes.PairRequest:
                {
                    var request = Deserialize<PairRequest>(payload);
                    if (request is null || string.IsNullOrWhiteSpace(request.DevicePublicKey))
                    {
                        return Error("bad_request", "缺少 devicePublicKey");
                    }

                    if (string.IsNullOrWhiteSpace(request.ClientNonce))
                    {
                        return Error(
                            "pairing_upgrade_required",
                            "手机端版本过旧，请升级后通过电脑身份指纹重新配对");
                    }

                    var result = context.Pairing.StartPairing(
                        request.DeviceName ?? "",
                        request.DevicePublicKey,
                        request.InstallId,
                        sourceKey,
                        request.ClientNonce);
                    if (!result.Ok)
                    {
                        return Error(result.Error, PairingErrorMessage(result.Error));
                    }

                    return Ok(MessageTypes.PairChallenge, new PairChallengeResponse(
                        result.PairingId!,
                        result.ServerPublicKey!,
                        result.ServerFingerprint!,
                        result.ServerSignature!));
                }

                case MessageTypes.PairConfirm:
                {
                    var request = Deserialize<PairConfirm>(payload);
                    if (request is null || string.IsNullOrWhiteSpace(request.PairingId) || string.IsNullOrWhiteSpace(request.Pin))
                    {
                        return Error("bad_request", "pair_confirm 参数缺失");
                    }

                    var (ok, pair, error) = context.Pairing.Confirm(request.PairingId, request.Pin);
                    if (!ok || pair is null)
                    {
                        return Error(error, "配对确认失败");
                    }

                    var device = context.Store.Add(pair.DeviceName, pair.PublicKey, pair.InstallId);
                    context.AutoUnlock.NotifyBaseStateChanged();
                    var successSignature = context.Identity.Sign(
                        PairingProtocol.CreateSuccessTranscript(
                            request.PairingId.Trim(),
                            pair.ClientNonce,
                            device.DeviceId));
                    return Ok(
                        MessageTypes.PairSuccess,
                        new PairSuccessResponse(device.DeviceId, device.Name, successSignature));
                }

                case MessageTypes.DeviceRevoke:
                {
                    var request = Deserialize<DeviceRevokeRequest>(payload);
                    if (request is null)
                    {
                        return Error("bad_request", "device_revoke 参数缺失");
                    }

                    var (verified, error) = context.Verifier.VerifyRevocation(request);
                    if (!verified)
                    {
                        return Error(error, "撤销请求被拒绝");
                    }

                    var removed = context.Store.Remove(request.DeviceId!.Trim());
                    if (removed)
                    {
                        context.AutoUnlock.NotifyBaseStateChanged();
                    }

                    return Ok(MessageTypes.DeviceRevokeResult, new DeviceRevokeResponse(true, removed));
                }

                case MessageTypes.Status:
                {
                    var request = Deserialize<StatusRequest>(payload);
                    var deviceId = request?.DeviceId?.Trim();
                    var paired = !string.IsNullOrWhiteSpace(deviceId)
                                 && context.Store.Devices.Any(device =>
                                     string.Equals(device.DeviceId, deviceId, StringComparison.Ordinal));
                    var credentialSet = context.Credentials.IsUsable;
                    var credentialRejected = context.AutoUnlock.CredentialRejected;
                    var providerConnected = context.Pipes.IsCredentialProviderConnected;
                    var scenarioActive = context.Pipes.IsUnlockScenarioActive;
                    // 开发模式仅当 CP 已连接且场景被拒绝时收紧；没有 CP 时保持旧的宽松行为。
                    var scenarioAllowed = context.DevMode
                        ? !providerConnected || scenarioActive
                        : scenarioActive;
                    var ready = paired
                                && (context.DevMode || credentialSet)
                                && !credentialRejected
                                && scenarioAllowed;

                    return Ok(MessageTypes.StatusResult, new StatusResponse(
                        MessageTypes.ProtocolVersion,
                        ServerVersion(),
                        Environment.MachineName,
                        true,
                        paired,
                        !string.IsNullOrWhiteSpace(deviceId) && !paired,
                        credentialSet,
                        credentialRejected,
                        providerConnected,
                        scenarioActive,
                        ready,
                        DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
                }

                case MessageTypes.Unlock:
                {
                    var request = Deserialize<UnlockRequest>(payload);
                    if (request is null)
                    {
                        return Error("bad_request", "unlock 参数缺失");
                    }

                    var (ok, error) = context.Verifier.Verify(request);
                    if (!ok)
                    {
                        return Error(error, "解锁请求被拒绝");
                    }

                    if (!context.DevMode)
                    {
                        if (!context.Credentials.IsUsable)
                        {
                            return Error("no_credential", "尚未保存 Windows 解锁凭据，请先在电脑托盘设置密码");
                        }

                        if (context.AutoUnlock.CredentialRejected)
                        {
                            return Error("password_invalid",
                                "保存的 Windows 密码已被系统拒绝，请在电脑托盘重新设置");
                        }
                    }

                    if (!context.Pipes.IsUnlockScenarioActive
                        && (!context.DevMode || context.Pipes.IsCredentialProviderConnected))
                    {
                        return Error("computer_not_locked", "电脑当前未锁定或解锁组件未就绪");
                    }

                    var requestId = context.AutoUnlock.RequestAutoUnlock();
                    if (requestId <= 0)
                    {
                        return Error("unlock_not_ready", "当前没有可用于自动解锁的已配对设备或凭据");
                    }

                    context.Activity.Record(request);
                    context.Outcomes.MarkAccepted(requestId, request.DeviceId!.Trim());
                    return Ok(MessageTypes.UnlockResult, new UnlockResultResponse(
                        true,
                        null,
                        requestId,
                        true,
                        false,
                        UnlockOutcomeStore.Accepted));
                }

                case MessageTypes.UnlockStatus:
                {
                    var request = Deserialize<UnlockStatusRequest>(payload);
                    if (request is null || string.IsNullOrWhiteSpace(request.DeviceId))
                    {
                        return Error("bad_request", "缺少 deviceId");
                    }

                    var status = request.RequestId <= 0
                        ? null
                        : context.Outcomes.Snapshot(request.RequestId, request.DeviceId.Trim());

                    if (status is null)
                    {
                        return Ok(MessageTypes.UnlockStatusResult, new UnlockStatusResponse(
                            request?.RequestId ?? 0,
                            UnlockOutcomeStore.Unknown,
                            false,
                            "unknown_request",
                            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                            false));
                    }

                    return Ok(MessageTypes.UnlockStatusResult, new UnlockStatusResponse(
                        status.RequestId,
                        status.State,
                        status.Success,
                        status.Error,
                        status.UpdatedAt,
                        status.Completed));
                }

                default:
                    return Error("unknown_type", $"未知消息类型: {type}");
            }
        }
        catch (JsonException)
        {
            return Error("bad_json", "JSON 解析失败");
        }
        catch (CryptographicException)
        {
            return Error("bad_key", "公钥格式无效");
        }
        catch (FormatException)
        {
            return Error("bad_key", "公钥编码格式无效");
        }
        catch (ArgumentException ex)
        {
            ServiceLog.Write($"[router] bad request: {ex.Message}");
            return Error("bad_request", "请求参数无效");
        }
        catch (Exception ex)
        {
            ServiceLog.Write($"[router] internal error: {ex}");
            return Error("internal", "服务处理请求时发生内部错误");
        }
    }

    private static T? Deserialize<T>(JsonElement element)
    {
        return element.ValueKind == JsonValueKind.Undefined
            ? default
            : JsonSerializer.Deserialize<T>(element.GetRawText(), JsonOpts);
    }

    private static string Ok(string type, object payload)
        => JsonSerializer.Serialize(new Response(type, payload), JsonOpts);

    private static string Error(string code, string message)
        => JsonSerializer.Serialize(new Response(MessageTypes.Error, new { code, message }), JsonOpts);

    private static string ServerVersion()
    {
        var version = typeof(MessageRouter).Assembly.GetName().Version;
        return version is null ? "0.0.0" : $"{version.Major}.{version.Minor}.{version.Build}";
    }

    private static string PairingErrorMessage(string error)
    {
        return error switch
        {
            "pairing_closed" => "请在电脑托盘中选择“配对新设备”后重试",
            "pairing_rate_limited" => "配对请求过于频繁，请稍后重试",
            "pairing_locked" => "配对尝试次数过多，请稍后重试",
            "pairing_busy" => "当前已有其他配对请求，请先完成或重新开启配对模式",
            _ => "配对请求被拒绝"
        };
    }
}

public sealed record RouterContext(
    DeviceStore Store,
    PairingManager Pairing,
    UnlockVerifier Verifier,
    AutoUnlockState AutoUnlock,
    PipeServer Pipes,
    CredentialStore Credentials,
    UnlockActivityState Activity,
    UnlockOutcomeStore Outcomes,
    bool DevMode,
    ServerIdentity Identity);
