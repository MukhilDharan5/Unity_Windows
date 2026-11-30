"""Independent OpenSSL TLS 1.3 peer; no third-party Python packages."""
import hashlib
import hmac
import json
import socket
import ssl
import struct
import sys

options = json.load(sys.stdin)


def connect(version):
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
    context.check_hostname = False
    context.verify_mode = ssl.CERT_NONE
    context.minimum_version = context.maximum_version = version
    raw = socket.create_connection(("127.0.0.1", options["port"]), timeout=5)
    return context.wrap_socket(raw, server_hostname="Unity Windows")


def exact(stream, size):
    data = bytearray()
    while len(data) < size:
        block = stream.recv(size - len(data))
        if not block:
            raise EOFError("Peer closed")
        data.extend(block)
    return data


def read(stream):
    length = struct.unpack(">I", exact(stream, 4))[0]
    assert 0 < length <= 524288
    return json.loads(exact(stream, length))


def send(stream, value):
    data = json.dumps(value, ensure_ascii=False).encode("utf-8")
    stream.sendall(struct.pack(">I", len(data)) + data)


try:
    with connect(ssl.TLSVersion.TLSv1_2):
        raise AssertionError("TLS 1.2 was accepted")
except ssl.SSLError:
    pass

with connect(ssl.TLSVersion.TLSv1_3) as stream:
    assert stream.version() == "TLSv1.3"
    assert hashlib.sha256(stream.getpeercert(binary_form=True)).hexdigest() == options["pin"]
    send(stream, {"type": "hello", "version": 1, "device_id": options["id"],
                  "name": "Independent OpenSSL peer", "capabilities": []})
    challenge = read(stream)
    proof = hmac.new(bytes.fromhex(options["secret"]),
                     f'unity-v1:{options["id"]}:{challenge["nonce"]}'.encode(), "sha256").hexdigest()
    send(stream, {"type": "proof", "mac": proof})
    assert read(stream)["type"] == "ready"
    assert read(stream)["type"] == "capabilities"
    # Repeated Unicode frames cross many TLS records, proving duplex progress.
    for _ in range(12):
        send(stream, {"type": "ping", "padding": "தமிழ் Windows 🖥️" * 600})
        assert read(stream)["type"] == "pong"
    print(json.dumps({"tls": stream.version(), "pin": True, "auth": True,
                      "tls12_rejected": True, "duplex_frames": 12}))
