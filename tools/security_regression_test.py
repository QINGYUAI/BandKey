#!/usr/bin/env python3
"""BandKey 安全加固回归测试。

覆盖：配对电脑身份签名/指纹、配对 PIN 锁定、时间戳容错、设备库损坏恢复、
备份文件生成和凭据包 fail-closed。
依赖：pip install websockets cryptography
"""
import asyncio
import base64
import json
import os
import shutil
import socket
import subprocess
import tempfile
import time
import urllib.request
import uuid
from pathlib import Path

from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec
from cryptography.hazmat.primitives.asymmetric.utils import decode_dss_signature

import websockets

from pairing_protocol import verify_pair_challenge, verify_pair_success


ROOT = Path(__file__).resolve().parent.parent
DOTNET_CANDIDATES = [
    Path.home() / ".dotnet10" / "dotnet.exe",
    Path.home() / ".dotnet" / "dotnet.exe",
]
SYSTEM_DOTNET = shutil.which("dotnet")
if SYSTEM_DOTNET:
    DOTNET_CANDIDATES.append(Path(SYSTEM_DOTNET))
DOTNET = next((path for path in DOTNET_CANDIDATES if path.exists()), DOTNET_CANDIDATES[0])
SERVICE_DLL = ROOT / "windows" / "BandKeyService" / "bin" / "Release" / "net10.0" / "BandKeyService.dll"
PIN = "123456"


def public_spki_b64(key) -> str:
    pub = key.public_key().public_bytes(
        serialization.Encoding.DER,
        serialization.PublicFormat.SubjectPublicKeyInfo,
    )
    return base64.b64encode(pub).decode()


def sign_p1363(key, data: bytes) -> str:
    der = key.sign(data, ec.ECDSA(hashes.SHA256()))
    r, s = decode_dss_signature(der)
    return base64.b64encode(r.to_bytes(32, "big") + s.to_bytes(32, "big")).decode()


def free_port() -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as sock:
        sock.bind(("0.0.0.0", 0))
        return sock.getsockname()[1]


def free_udp_port() -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as sock:
        sock.bind(("0.0.0.0", 0))
        return sock.getsockname()[1]


def wait_health(port: int, process: subprocess.Popen) -> None:
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
    deadline = time.time() + 15
    while time.time() < deadline:
        if process.poll() is not None:
            raise RuntimeError("BandKeyService 提前退出")
        try:
            with opener.open(f"http://127.0.0.1:{port}/health", timeout=1) as response:
                if response.read().decode() == "ok":
                    return
        except Exception:
            time.sleep(0.2)
    raise RuntimeError("BandKeyService 启动超时")


def get_json(port: int, path: str):
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
    with opener.open(f"http://127.0.0.1:{port}{path}", timeout=3) as response:
        return json.loads(response.read().decode())


def post_json(port: int, path: str, payload: dict | None = None):
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
    request = urllib.request.Request(
        f"http://127.0.0.1:{port}{path}",
        data=json.dumps(payload or {}).encode("utf-8"),
        headers={"Content-Type": "application/json"},
        method="POST",
    )
    with opener.open(request, timeout=3) as response:
        return json.loads(response.read().decode())


def open_pairing(port: int) -> None:
    result = post_json(port, "/pairing/open")
    assert result["ok"] is True, result


def start_service(
    port: int,
    config: Path,
    pipe_suffix: str,
    lan_tcp_port: int,
    lan_udp_port: int,
    dev_mode: bool = True,
) -> subprocess.Popen:
    arguments = [
        str(DOTNET),
        str(SERVICE_DLL),
        "--urls",
        f"http://127.0.0.1:{port}",
        "--config",
        str(config),
        "--pair-pin",
        PIN,
        "--pipe-suffix",
        pipe_suffix,
        "--lan-tcp-port",
        str(lan_tcp_port),
        "--lan-udp-port",
        str(lan_udp_port),
    ]
    if dev_mode:
        arguments.append("--dev")

    return subprocess.Popen(
        arguments,
        cwd=str(ROOT),
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
        encoding="utf-8",
        errors="replace",
    )


def stop_service(process: subprocess.Popen | None) -> str:
    if process is None:
        return ""
    if process.poll() is None:
        process.terminate()
    try:
        output, _ = process.communicate(timeout=8)
    except subprocess.TimeoutExpired:
        process.kill()
        output, _ = process.communicate(timeout=5)
    return output


def test_rejects_shared_data_directory(
    temp: Path,
    port: int,
    pipe_suffix: str,
    lan_tcp_port: int,
    lan_udp_port: int,
) -> None:
    shared_directory = temp / "shared"
    shared_directory.mkdir()
    process = start_service(
        port,
        shared_directory / "devices.json",
        pipe_suffix + "_shared",
        lan_tcp_port,
        lan_udp_port,
        dev_mode=False,
    )
    try:
        output, _ = process.communicate(timeout=10)
    except subprocess.TimeoutExpired:
        stop_service(process)
        raise AssertionError("服务未拒绝共享数据目录，且仍在运行")

    assert process.returncode != 0, "服务不应在共享目录上启动"
    assert "ACL" in output, output


def test_rejects_reparse_data_directory(
    temp: Path,
    port: int,
    pipe_suffix: str,
    lan_tcp_port: int,
    lan_udp_port: int,
) -> None:
    target = temp / "reparse_target"
    target.mkdir()
    link = temp / "bandkey_reparse_link"
    created = subprocess.run(
        ["cmd", "/c", "mklink", "/J", str(link), str(target)],
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
    )
    if created.returncode != 0:
        raise AssertionError(f"无法创建目录联接：{created.stdout}{created.stderr}")

    try:
        process = start_service(
            port,
            link / "devices.json",
            pipe_suffix + "_reparse",
            lan_tcp_port,
            lan_udp_port,
        )
        try:
            output, _ = process.communicate(timeout=10)
        except subprocess.TimeoutExpired:
            stop_service(process)
            raise AssertionError("服务未拒绝重解析点数据目录，且仍在运行")

        assert process.returncode != 0, "服务不应在重解析点目录上启动"
        assert "重解析点" in output, output
    finally:
        subprocess.run(
            ["cmd", "/c", "rmdir", str(link)],
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
        )


async def send(ws, message: dict) -> dict:
    await ws.send(json.dumps(message))
    return json.loads(await ws.recv())


async def pair(ws, key, pin: str) -> dict:
    client_nonce = uuid.uuid4().hex
    client_public_key = public_spki_b64(key)
    challenge = await send(
        ws,
        {
            "type": "pair_request",
            "payload": {
                "deviceName": "安全回归设备",
                "devicePublicKey": client_public_key,
                "clientNonce": client_nonce,
            },
        },
    )
    assert challenge["type"] == "pair_challenge", challenge
    server_public_key = verify_pair_challenge(
        challenge["payload"],
        client_nonce,
        client_public_key,
    )
    result = await send(
        ws,
        {
            "type": "pair_confirm",
            "payload": {"pairingId": challenge["payload"]["pairingId"], "pin": pin},
        },
    )
    if result.get("type") == "pair_success":
        payload = result["payload"]
        verify_pair_success(
            payload,
            challenge["payload"]["pairingId"],
            client_nonce,
            payload["deviceId"],
            server_public_key,
        )
    return result


async def test_pairing_requires_window(url: str) -> None:
    key = ec.generate_private_key(ec.SECP256R1())
    async with websockets.connect(url) as ws:
        result = await send(
            ws,
            {
                "type": "pair_request",
                "payload": {
                    "deviceName": "未开启配对模式",
                    "devicePublicKey": public_spki_b64(key),
                    "clientNonce": uuid.uuid4().hex,
                },
            },
        )
        assert result["payload"]["code"] == "pairing_closed", result


async def test_pairing_rejects_missing_nonce(url: str) -> None:
    key = ec.generate_private_key(ec.SECP256R1())
    async with websockets.connect(url) as ws:
        result = await send(
            ws,
            {
                "type": "pair_request",
                "payload": {
                    "deviceName": "旧版客户端",
                    "devicePublicKey": public_spki_b64(key),
                },
            },
        )
        assert result["payload"]["code"] == "pairing_upgrade_required", result


async def test_websocket_message_limit(url: str) -> None:
    async with websockets.connect(url) as ws:
        await ws.send("x" * (16 * 1024 + 1))
        try:
            await asyncio.wait_for(ws.recv(), timeout=3)
        except websockets.ConnectionClosed as exc:
            assert exc.code == 1009, exc
            return
        raise AssertionError("超大 WebSocket 消息未被拒绝")


def test_lan_message_limit(port: int) -> None:
    with socket.create_connection(("127.0.0.1", port), timeout=5) as sock:
        sock.settimeout(5)
        try:
            sock.sendall(b"x" * (16 * 1024 + 1024))
        except (BrokenPipeError, ConnectionResetError):
            return

        try:
            remaining = sock.recv(1)
        except ConnectionResetError:
            remaining = b""
        assert remaining == b"", "LAN 超长无换行消息未触发断连"


def test_lan_source_connection_limit(port: int) -> None:
    sockets: list[socket.socket] = []
    try:
        for _ in range(4):
            sockets.append(socket.create_connection(("127.0.0.1", port), timeout=5))

        rejected = socket.create_connection(("127.0.0.1", port), timeout=5)
        rejected.settimeout(3)
        try:
            assert rejected.recv(1) == b"", "第 5 个同源 LAN 连接未被拒绝"
        finally:
            rejected.close()

        sockets.pop().close()
        time.sleep(0.2)

        recovered = socket.create_connection(("127.0.0.1", port), timeout=5)
        try:
            recovered.sendall(
                b'{"type":"status","payload":{}}\n'
            )
            response = recovered.recv(4096)
            assert b'"status_result"' in response, response
        finally:
            recovered.close()
    finally:
        for sock in sockets:
            sock.close()


def test_credential_bundle(port: int, data_dir: Path) -> None:
    username = "AUDIT\\bundle-test"
    password = "BandKey-Bundle-Test-Only"
    result = post_json(
        port,
        "/credential",
        {"username": username, "password": password},
    )
    assert result.get("ok") is True, result

    bundle = data_dir / "credential.bundle"
    legacy_username = data_dir / "username.txt"
    legacy_credential = data_dir / "credential.dat"
    assert bundle.exists() and bundle.stat().st_size > 0, "未生成凭据单文件"
    assert legacy_username.exists(), "未生成兼容用户名文件"
    assert legacy_credential.exists(), "未生成兼容凭据文件"
    assert password.encode("utf-16le") not in bundle.read_bytes(), "凭据包包含明文密码"
    assert password.encode("utf-16le") not in legacy_credential.read_bytes(), "旧凭据包含明文密码"
    assert get_json(port, "/status")["credentialSet"] is True

    username_backup = data_dir / "username.txt.bundle-test"
    credential_backup = data_dir / "credential.dat.bundle-test"
    legacy_username.replace(username_backup)
    legacy_credential.replace(credential_backup)
    try:
        assert get_json(port, "/status")["credentialSet"] is True, "单文件凭据不可用"

        bundle.write_bytes(b"corrupt credential bundle")
        assert get_json(port, "/status")["credentialSet"] is False, "损坏的凭据包未 fail closed"

        bundle.unlink()
        username_backup.replace(legacy_username)
        credential_backup.replace(legacy_credential)
        assert get_json(port, "/status")["credentialSet"] is True, "旧格式凭据回退失败"
    finally:
        if username_backup.exists():
            username_backup.replace(legacy_username)
        if credential_backup.exists():
            credential_backup.replace(legacy_credential)


async def test_pairing_lock(url: str) -> str:
    key = ec.generate_private_key(ec.SECP256R1())
    client_nonce = uuid.uuid4().hex
    client_public_key = public_spki_b64(key)
    async with websockets.connect(url) as ws:
        challenge = await send(
            ws,
            {
                "type": "pair_request",
                "payload": {
                    "deviceName": "锁定测试",
                    "devicePublicKey": client_public_key,
                    "clientNonce": client_nonce,
                },
            },
        )
        assert challenge["type"] == "pair_challenge", challenge
        server_public_key = verify_pair_challenge(
            challenge["payload"],
            client_nonce,
            client_public_key,
        )
        fingerprint = challenge["payload"]["serverFingerprint"]
        pairing_id = challenge["payload"]["pairingId"]
        for attempt in range(1, 6):
            result = await send(
                ws,
                {
                    "type": "pair_confirm",
                    "payload": {"pairingId": pairing_id, "pin": "000000"},
                },
            )
            expected = "pairing_locked" if attempt == 5 else "wrong_pin"
            assert result["payload"]["code"] == expected, (attempt, result)

        result = await send(
            ws,
            {
                "type": "pair_confirm",
                "payload": {"pairingId": pairing_id, "pin": PIN},
            },
        )
        assert result["payload"]["code"] == "unknown_pairing", result
        assert verify_pair_challenge(
            challenge["payload"],
            client_nonce,
            client_public_key,
        ) == server_public_key
        return fingerprint


async def test_server_identity_persists(url: str, expected_fingerprint: str) -> None:
    key = ec.generate_private_key(ec.SECP256R1())
    client_nonce = uuid.uuid4().hex
    client_public_key = public_spki_b64(key)
    async with websockets.connect(url) as ws:
        challenge = await send(
            ws,
            {
                "type": "pair_request",
                "payload": {
                    "deviceName": "身份持久化测试",
                    "devicePublicKey": client_public_key,
                    "clientNonce": client_nonce,
                },
            },
        )
        verify_pair_challenge(challenge["payload"], client_nonce, client_public_key)
        assert challenge["payload"]["serverFingerprint"] == expected_fingerprint


async def test_timestamps(url: str) -> None:
    key = ec.generate_private_key(ec.SECP256R1())
    async with websockets.connect(url) as ws:
        paired = await pair(ws, key, PIN)
        assert paired["type"] == "pair_success", paired
        device_id = paired["payload"]["deviceId"]

        for timestamp in (int(time.time()) - 121, -9223372036854775808):
            nonce = uuid.uuid4().hex
            signature = sign_p1363(
                key, f"unlock:{device_id}:{nonce}:{timestamp}".encode()
            )
            result = await send(
                ws,
                {
                    "type": "unlock",
                    "payload": {
                        "deviceId": device_id,
                        "nonce": nonce,
                        "timestamp": timestamp,
                        "signature": signature,
                        "method": "phone",
                    },
                },
            )
            assert result["payload"]["code"] == "timestamp_out_of_range", result

        timestamp = int(time.time()) - 90
        nonce = uuid.uuid4().hex
        signature = sign_p1363(
            key, f"unlock:{device_id}:{nonce}:{timestamp}".encode()
        )
        result = await send(
            ws,
            {
                "type": "unlock",
                "payload": {
                    "deviceId": device_id,
                    "nonce": nonce,
                    "timestamp": timestamp,
                    "signature": signature,
                    "method": "phone",
                },
            },
        )
        assert result["type"] == "unlock_result" and result["payload"]["ok"], result


async def add_second_device(url: str) -> None:
    key = ec.generate_private_key(ec.SECP256R1())
    async with websockets.connect(url) as ws:
        paired = await pair(ws, key, PIN)
        assert paired["type"] == "pair_success", paired


async def test_pairing_request_rate_limit(url: str) -> None:
    async with websockets.connect(url) as ws:
        for index in range(2):
            key = ec.generate_private_key(ec.SECP256R1())
            challenge = await send(
                ws,
                {
                    "type": "pair_request",
                    "payload": {
                        "deviceName": f"速率测试 {index}",
                        "devicePublicKey": public_spki_b64(key),
                        "clientNonce": uuid.uuid4().hex,
                    },
                },
            )
            assert challenge["type"] == "pair_challenge", challenge

        key = ec.generate_private_key(ec.SECP256R1())
        limited = await send(
            ws,
            {
                "type": "pair_request",
                "payload": {
                    "deviceName": "速率限制",
                    "devicePublicKey": public_spki_b64(key),
                    "clientNonce": uuid.uuid4().hex,
                },
            },
        )
        assert limited["payload"]["code"] == "pairing_rate_limited", limited


def main() -> None:
    for key in ("HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "http_proxy", "https_proxy", "all_proxy"):
        os.environ.pop(key, None)
    os.environ["NO_PROXY"] = "127.0.0.1,localhost"

    if not DOTNET.exists() or not SERVICE_DLL.exists():
        raise SystemExit("未找到 dotnet 或 BandKeyService.dll，请先以 Release 构建")

    with tempfile.TemporaryDirectory(prefix="bandkey_security_") as temp_dir:
        temp = Path(temp_dir)
        config = temp / "devices.json"
        port = free_port()
        lan_tcp_port = free_port()
        while lan_tcp_port == port:
            lan_tcp_port = free_port()
        lan_udp_port = free_udp_port()
        pipe_suffix = f"_security_{os.getpid()}"
        url = f"ws://127.0.0.1:{port}/bandkey"
        process = None
        try:
            test_rejects_shared_data_directory(
                temp,
                port,
                pipe_suffix,
                lan_tcp_port,
                lan_udp_port,
            )
            test_rejects_reparse_data_directory(
                temp,
                port,
                pipe_suffix,
                lan_tcp_port,
                lan_udp_port,
            )
            process = start_service(port, config, pipe_suffix, lan_tcp_port, lan_udp_port)
            wait_health(port, process)

            asyncio.run(test_pairing_requires_window(url))
            asyncio.run(test_websocket_message_limit(url))
            test_lan_message_limit(lan_tcp_port)
            test_lan_source_connection_limit(lan_tcp_port)
            open_pairing(port)
            asyncio.run(test_pairing_rejects_missing_nonce(url))
            identity_fingerprint = asyncio.run(test_pairing_lock(url))
            asyncio.run(test_timestamps(url))
            asyncio.run(add_second_device(url))
            asyncio.run(test_pairing_request_rate_limit(url))

            devices = get_json(port, "/devices")
            assert len(devices) == 2, devices
            assert (temp / "devices.json.bak").exists(), "第二次保存后未生成备份"
            assert (temp / "server-identity.dat").exists(), "未生成电脑身份密钥"
            test_credential_bundle(port, temp)

            stop_service(process)
            process = None
            config.write_text("{ broken json", encoding="utf-8")

            process = start_service(port, config, pipe_suffix, lan_tcp_port, lan_udp_port)
            wait_health(port, process)
            recovered = get_json(port, "/devices")
            assert len(recovered) == 1, recovered
            assert json.loads(config.read_text(encoding="utf-8"))["Devices"], "主文件未修复"
            assert not (temp / "devices.json.tmp").exists(), "残留临时文件"
            open_pairing(port)
            asyncio.run(test_server_identity_persists(url, identity_fingerprint))

            print("security_regression: PASS")
        finally:
            output = stop_service(process)
            if output and os.environ.get("BANDKEY_TEST_VERBOSE") == "1":
                print(output)


if __name__ == "__main__":
    main()
