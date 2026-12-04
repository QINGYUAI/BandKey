#!/usr/bin/env python3
"""局域网通道冒烟测试：UDP 发现 + TCP 配对/解锁。"""
import argparse
import json
import os
import socket
import sys
import time
import urllib.request
import uuid

sys.path.insert(0, os.path.dirname(__file__))
from pairing_protocol import verify_pair_challenge, verify_pair_success  # noqa: E402
from simulate_phone import load_or_create_key, public_spki_b64, sign_p1363  # noqa: E402


def send_line(stream, obj):
    stream.write((json.dumps(obj, ensure_ascii=False) + "\n").encode("utf-8"))
    stream.flush()


def read_line(stream):
    line = stream.readline()
    if not line:
        raise RuntimeError("connection closed")
    return json.loads(line.decode("utf-8"))


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--pin", default="123456")
    parser.add_argument("--tcp-port", type=int, default=47321)
    parser.add_argument("--udp-port", type=int, default=47322)
    parser.add_argument("--keyfile", default=os.path.join(os.environ.get("TEMP", "."), "bandkey_lan_key.pem"))
    parser.add_argument("--dev-http-port", type=int, default=0, help="开发模式下通过本机 HTTP 开启配对窗口")
    args = parser.parse_args()

    if args.dev_http_port:
        request = urllib.request.Request(
            f"http://{args.host}:{args.dev_http_port}/pairing/open",
            data=b"{}",
            headers={"Content-Type": "application/json"},
            method="POST",
        )
        with urllib.request.urlopen(request, timeout=3) as response:
            print("open_pairing:", response.read().decode("utf-8"))

    udp = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    udp.settimeout(3)
    udp.sendto(b"BANDKEY_DISCOVER", (args.host, args.udp_port))
    discovery, _ = udp.recvfrom(4096)
    print("discover:", discovery.decode("utf-8"))
    discovered = json.loads(discovery.decode("utf-8"))
    if discovered.get("port") != args.tcp_port:
        raise RuntimeError(f"发现响应端口不正确：{discovered.get('port')}")
    udp.close()

    key = load_or_create_key(args.keyfile)
    client_public_key = public_spki_b64(key)
    client_nonce = uuid.uuid4().hex
    sock = socket.create_connection((args.host, args.tcp_port), 5)
    sock.settimeout(10)
    stream = sock.makefile("rwb")
    try:
        send_line(stream, {
            "type": "pair_request",
            "payload": {
                "deviceName": "LAN-Test",
                "devicePublicKey": client_public_key,
                "clientNonce": client_nonce,
            },
        })
        challenge = read_line(stream)
        print("pair_challenge:", challenge)
        if challenge.get("type") != "pair_challenge":
            raise RuntimeError(f"配对请求未进入挑战阶段：{challenge}")
        try:
            server_public_key = verify_pair_challenge(
                challenge["payload"],
                client_nonce,
                client_public_key,
            )
        except ValueError as error:
            raise RuntimeError(str(error)) from error
        pairing_id = challenge["payload"]["pairingId"]

        send_line(stream, {
            "type": "pair_confirm",
            "payload": {"pairingId": pairing_id, "pin": args.pin},
        })
        success = read_line(stream)
        print("pair_success:", success)
        if success.get("type") != "pair_success":
            raise RuntimeError(f"配对确认失败：{success}")
        device_id = success["payload"]["deviceId"]
        try:
            verify_pair_success(
                success["payload"],
                pairing_id,
                client_nonce,
                device_id,
                server_public_key,
            )
        except ValueError as error:
            raise RuntimeError(str(error)) from error

        send_line(stream, {
            "type": "status",
            "payload": {"deviceId": device_id},
        })
        status = read_line(stream)
        print("status_result:", status)
        if status.get("payload", {}).get("protocolVersion", 0) < 3:
            raise SystemExit(1)
        if not status.get("payload", {}).get("paired"):
            raise SystemExit(1)

        nonce = uuid.uuid4().hex
        timestamp = int(time.time())
        data = f"unlock:{device_id}:{nonce}:{timestamp}".encode("utf-8")
        send_line(stream, {
            "type": "unlock",
            "payload": {
                "deviceId": device_id,
                "nonce": nonce,
                "timestamp": timestamp,
                "signature": sign_p1363(key, data),
            },
        })
        result = read_line(stream)
        print("unlock_result:", result)
        if not result.get("payload", {}).get("accepted"):
            raise SystemExit(1)
    finally:
        stream.close()
        sock.close()


if __name__ == "__main__":
    main()
