import gzip

import pytest

from bazaarlens.facts.run_payload import RunPayloadError, _MessagePack, decode_run_payload
from tests.bundle_fixtures import _msgpack


def test_expansion_limit():
    compressed = gzip.compress(bytes(1024**2)) * 64 + gzip.compress(b"x")
    with pytest.raises(RunPayloadError) as exc:
        decode_run_payload(compressed)
    assert exc.value.reason == "run_payload_decompressed_too_large"


@pytest.mark.parametrize(
    ("wire", "reason"),
    [
        (_msgpack([5] + [None] * 7), "payload_version_unsupported"),
        (b"\x98\x06", "run_payload_decode_failed"),
        (_msgpack([6] + [None] * 7) + b"x", "run_payload_decode_failed"),
    ],
)
def test_invalid_payload(wire, reason):
    with pytest.raises(RunPayloadError) as exc:
        decode_run_payload(gzip.compress(wire))
    assert exc.value.reason == reason


@pytest.mark.parametrize("timestamp", [-62135596800001, 253402300800000])
def test_timestamp_overflow(timestamp):
    root = [6, None, None, [None] * 3 + [timestamp] + [None] * 18, None, [], None, None]
    with pytest.raises(RunPayloadError, match="times") as exc:
        decode_run_payload(gzip.compress(_msgpack(root)))
    assert exc.value.reason == "run_payload_decode_failed"
    root[3][3] = 0
    assert decode_run_payload(gzip.compress(_msgpack(root)))[3][3] == "1970-01-01T00:00:00.000Z"


@pytest.mark.parametrize(
    ("wire", "value"),
    [
        ("ca3fc00000", 1.5),
        ("cbc004000000000000", -2.5),
        ("ccff", 255),
        ("cdabcd", 43981),
        ("ce80000001", 2147483649),
        ("cf8000000000000001", 2**63 + 1),
        ("d080", -128),
        ("d1ff00", -256),
        ("d2ffff0000", -65536),
        ("d3fffffffe00000000", -(2**33)),
        ("d90161", "a"),
        ("da0002c3a9", "é"),
        ("db0000000162", "b"),
        ("dc0002e0ff", [-32, -1]),
        ("dd0000000103", [3]),
        ("de00010102", {1: 2}),
        ("df00000001a161ff", {"a": -1}),
    ],
)
def test_wire_vectors(wire, value):
    assert _MessagePack(bytes.fromhex(wire)).unpack() == value


@pytest.mark.parametrize("marker", range(0xD4, 0xD9))
def test_unsupported_fixed_extensions(marker):
    with pytest.raises(ValueError, match="unsupported"):
        _MessagePack(bytes([marker])).unpack()
