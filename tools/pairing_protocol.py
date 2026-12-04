#!/usr/bin/env python3
"""BandKey 配对协议 v3 的服务端身份校验工具。"""
import base64
import hashlib

from cryptography.exceptions import InvalidSignature
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec


def server_fingerprint(public_key_spki_b64: str) -> str:
    spki = base64.b64decode(public_key_spki_b64, validate=True)
    short_hash = hashlib.sha256(spki).digest()[:8].hex().upper()
    return "-".join(short_hash[index : index + 4] for index in range(0, 16, 4))


def verify_server_signature(
    public_key_spki_b64: str,
    data: bytes,
    signature_b64: str,
) -> bool:
    try:
        public_key = serialization.load_der_public_key(
            base64.b64decode(public_key_spki_b64, validate=True)
        )
        public_key.verify(
            base64.b64decode(signature_b64, validate=True),
            data,
            ec.ECDSA(hashes.SHA256()),
        )
        return True
    except (InvalidSignature, TypeError, ValueError):
        return False


def verify_pair_challenge(
    payload: dict,
    client_nonce: str,
    client_public_key: str,
) -> str:
    pairing_id = str(payload.get("pairingId", "")).strip()
    server_public_key = str(payload.get("serverPublicKey", "")).strip()
    server_fingerprint_value = str(payload.get("serverFingerprint", "")).strip()
    server_signature = str(payload.get("serverSignature", "")).strip()
    if not all(
        (pairing_id, server_public_key, server_fingerprint_value, server_signature)
    ):
        raise ValueError("pair_challenge 缺少服务端身份字段")

    actual_fingerprint = server_fingerprint(server_public_key)
    if actual_fingerprint != server_fingerprint_value:
        raise ValueError("pair_challenge 服务端身份指纹不一致")

    transcript = "\n".join(
        (
            "bandkey-pair-challenge-v1",
            pairing_id,
            client_nonce.strip(),
            client_public_key.strip(),
            server_public_key,
        )
    ).encode("utf-8")
    if not verify_server_signature(server_public_key, transcript, server_signature):
        raise ValueError("pair_challenge 服务端身份签名无效")
    return server_public_key


def verify_pair_success(
    payload: dict,
    pairing_id: str,
    client_nonce: str,
    device_id: str,
    server_public_key: str,
) -> None:
    server_signature = str(payload.get("serverSignature", "")).strip()
    if not server_signature:
        raise ValueError("pair_success 缺少服务端签名")

    transcript = "\n".join(
        (
            "bandkey-pair-success-v1",
            pairing_id.strip(),
            client_nonce.strip(),
            device_id.strip(),
        )
    ).encode("utf-8")
    if not verify_server_signature(server_public_key, transcript, server_signature):
        raise ValueError("pair_success 服务端身份签名无效")
