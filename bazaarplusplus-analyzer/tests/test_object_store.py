import hashlib
import uuid
from datetime import UTC, datetime

import httpx
import pytest

import bazaarlens.object_store as object_store_module
from bazaarlens.object_store import (
    CLOUDFLARE_API,
    ObjectStoreError,
    R2ObjectStore,
    derive_s3_credentials,
)

ACCOUNT = "a" * 32
TOKEN_ID = "b" * 32


class _Verify:
    def __init__(self, *responses: httpx.Response) -> None:
        self.responses = list(responses)
        self.requests: list[httpx.Request] = []

    def handler(self, request: httpx.Request) -> httpx.Response:
        self.requests.append(request)
        if not self.responses:
            raise httpx.ConnectError("no response scripted")
        return self.responses.pop(0)

    def client(self) -> httpx.Client:
        return httpx.Client(transport=httpx.MockTransport(self.handler))


def _verified(token_id: str = TOKEN_ID, status: str = "active", *, code: int = 200, success=True):
    return httpx.Response(
        code, json={"success": success, "errors": [], "result": {"id": token_id, "status": status}}
    )


def _token() -> str:
    return f"token-{uuid.uuid4()}"


def test_s3_pair_is_the_verified_token_id_and_the_sha256_of_the_token() -> None:
    token = _token()
    verify = _Verify(_verified())
    with verify.client() as client:
        access_key_id, secret = derive_s3_credentials(
            f" {token} ", account_id=ACCOUNT.upper(), client=client
        )
        again = derive_s3_credentials(token, account_id=ACCOUNT, client=client)

    assert (access_key_id, secret) == (TOKEN_ID, hashlib.sha256(token.encode()).hexdigest())
    assert again == (access_key_id, secret)
    assert len(verify.requests) == 1
    assert str(verify.requests[0].url) == f"{CLOUDFLARE_API}/accounts/{ACCOUNT}/tokens/verify"
    assert verify.requests[0].headers["authorization"] == f"Bearer {token}"


def test_an_account_token_verifies_again_under_another_account() -> None:
    token = _token()
    other = "c" * 32
    verify = _Verify(_verified(), _verified())
    with verify.client() as client:
        derive_s3_credentials(token, account_id=ACCOUNT, client=client)
        derive_s3_credentials(token, account_id=other, client=client)

    assert [str(request.url) for request in verify.requests] == [
        f"{CLOUDFLARE_API}/accounts/{ACCOUNT}/tokens/verify",
        f"{CLOUDFLARE_API}/accounts/{other}/tokens/verify",
    ]


def test_a_malformed_account_id_fails_before_deriving_credentials() -> None:
    with pytest.raises(ValueError, match="CLOUDFLARE_ACCOUNT_ID must be"):
        derive_s3_credentials(_token(), account_id="not-an-account")


def test_aws_s3_get_object_signature_vector() -> None:
    # https://docs.aws.amazon.com/AmazonS3/latest/API/sig-v4-header-based-auth.html
    headers = {
        "host": "examplebucket.s3.amazonaws.com",
        "range": "bytes=0-9",
        "x-amz-date": "20130524T000000Z",
        "x-amz-content-sha256": hashlib.sha256(b"").hexdigest(),
    }
    canonical, _ = object_store_module._canonical_request("GET", "/test.txt", headers)
    assert hashlib.sha256(canonical.encode()).hexdigest() == (
        "7344ae5b7ee6c3e7e6b0fe0640412a37625d1fbfff95c48bbb2dc43964946972"
    )
    assert object_store_module._authorization(
        "GET",
        "/test.txt",
        headers,
        "AKIAIOSFODNN7EXAMPLE",
        "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY",
        "us-east-1",
    ) == (
        "AWS4-HMAC-SHA256 Credential=AKIAIOSFODNN7EXAMPLE/20130524/us-east-1/s3/aws4_request, "
        "SignedHeaders=host;range;x-amz-content-sha256;x-amz-date, "
        "Signature=f0e8bdb87c964420e857bd35b5d6ed310bd44f0170aba48dd91039c6036bdb41"
    )


_BODY = b'{"ok":true}\n'
_HEADERS = {
    "content-length": str(len(_BODY)),
    "cache-control": "public,max-age=60,must-revalidate",
    "content-type": "application/json",
    "last-modified": "Tue, 11 Aug 2026 00:00:00 GMT",
}


def _store(http: httpx.Client) -> R2ObjectStore:
    return R2ObjectStore(
        account_id=ACCOUNT.upper(),
        bucket="bucket",
        api_token=_token(),
        prefix="metrics/v6",
        http_client=http,
    )


@pytest.mark.parametrize("metadata", [True, False])
def test_r2_signed_requests_and_optional_digest(metadata) -> None:
    digest = hashlib.sha256(_BODY).hexdigest()
    headers = dict(_HEADERS)
    if metadata:
        headers["x-amz-meta-sha256"] = digest
    verify = _Verify(
        _verified(),
        httpx.Response(200, headers=headers),
        httpx.Response(200, headers=headers, content=_BODY),
        httpx.Response(200),
    )
    key = "heroes/空 +%?#.json"
    with verify.client() as http:
        store = _store(http)
        stat = store.stat(key)
        observed = store.get(key)
        store.put(
            key, _BODY, cache_control=headers["cache-control"], content_type="application/json"
        )
        with pytest.raises(ValueError, match="invalid"):
            store.get("../escape")
    assert stat is not None and stat.key == key and stat.bytes == len(_BODY)
    assert stat.last_modified == datetime(2026, 8, 11, tzinfo=UTC)
    assert stat.sha256 == (digest if metadata else None)
    assert observed is not None and observed.body == _BODY and observed.stat.sha256 == digest
    _, head, get, put = verify.requests
    assert [head.method, get.method, put.method] == ["HEAD", "GET", "PUT"]
    for request in (head, get, put):
        assert request.url.host == f"{ACCOUNT}.r2.cloudflarestorage.com"
        assert request.url.raw_path == b"/bucket/metrics/v6/heroes/%E7%A9%BA%20%2B%25%3F%23.json"
        assert (
            request.headers["x-amz-content-sha256"] == hashlib.sha256(request.content).hexdigest()
        )
        day = request.headers["x-amz-date"][:8]
        assert request.headers["authorization"].startswith(
            f"AWS4-HMAC-SHA256 Credential={TOKEN_ID}/{day}/auto/s3/aws4_request, "
        )
        assert request.extensions["timeout"]["read"] == 60
    assert put.content == _BODY
    assert put.headers["content-type"] == "application/json"
    assert put.headers["cache-control"] == headers["cache-control"]
    assert put.headers["x-amz-meta-sha256"] == digest


def test_only_read_404_means_missing() -> None:
    verify = _Verify(_verified(), *(httpx.Response(status) for status in (404, 404, 404, 403, 403)))
    with verify.client() as http:
        store = _store(http)
        assert store.stat("missing") is None
        assert store.get("missing") is None
        with pytest.raises(ObjectStoreError, match="put failed"):
            store.put("missing", b"", cache_control="cache")
        with pytest.raises(ObjectStoreError, match="stat failed"):
            store.stat("denied")
        with pytest.raises(ObjectStoreError, match="get failed"):
            store.get("denied")


def test_transient_failures_retry_with_a_limit(monkeypatch) -> None:
    delays = []
    monkeypatch.setattr(object_store_module.time, "sleep", delays.append)
    verify = _Verify(_verified(), httpx.Response(503), httpx.Response(200))
    with verify.client() as http:
        store = _store(http)
        store.put("key", _BODY, cache_control="cache")
        assert verify.requests[1].content == verify.requests[2].content == _BODY
        with pytest.raises(ObjectStoreError, match="get failed") as failure:
            store.get("key")
    assert isinstance(failure.value.__cause__, httpx.ConnectError)
    assert delays == [1, 1, 2]


def test_r2_rejects_inconsistent_metadata() -> None:
    verify = _Verify(
        _verified(),
        httpx.Response(200, headers={**_HEADERS, "x-amz-meta-sha256": "short"}),
        httpx.Response(200),
        httpx.Response(200, headers=_HEADERS, content=b"wrong"),
    )
    with verify.client() as http:
        store = _store(http)
        with pytest.raises(ObjectStoreError, match="sha256 metadata is malformed"):
            store.stat("bad")
        with pytest.raises(ObjectStoreError, match="metadata is incomplete"):
            store.stat("bad")
        with pytest.raises(ObjectStoreError, match="differs from bytes"):
            store.get("bad")


def test_r2_configuration_is_validated_before_any_request() -> None:
    verify = _Verify()
    with verify.client() as http:
        for kwargs, message in (
            (
                {
                    "account_id": ACCOUNT,
                    "bucket": "bucket",
                    "api_token": "t",
                    "prefix": "../escape",
                },
                "invalid",
            ),
            ({"account_id": "", "bucket": "bucket", "api_token": "t"}, "Complete R2"),
            ({"account_id": ACCOUNT, "bucket": "bucket", "api_token": ""}, "Complete R2"),
            (
                {"account_id": "account", "bucket": "bucket", "api_token": "t"},
                "CLOUDFLARE_ACCOUNT_ID",
            ),
            (
                {"account_id": ACCOUNT, "bucket": "Bad_Bucket", "api_token": "t"},
                "Invalid R2 bucket",
            ),
        ):
            with pytest.raises(ValueError, match=message):
                R2ObjectStore(http_client=http, **kwargs)
    assert verify.requests == []


@pytest.mark.parametrize(
    ("response", "message"),
    (
        (
            _verified(code=401, success=False),
            "Cloudflare rejected CLOUDFLARE_API_TOKEN: HTTP 401; it must be an Account API Token",
        ),
        (httpx.Response(500, text="not json"), "HTTP 500"),
        (
            httpx.Response(200, json={"success": True, "result": {"status": "active"}}),
            "no token id",
        ),
        (_verified(status="expired"), "is expired, not active"),
        (None, "verification failed"),
    ),
)
def test_a_rejected_malformed_or_failed_verification_fails_and_is_retried(
    response, message
) -> None:
    token = _token()
    first = [] if response is None else [response]
    verify = _Verify() if response is None else _Verify(*first, _verified())
    with verify.client() as http:
        with pytest.raises(ObjectStoreError, match=message):
            R2ObjectStore(account_id=ACCOUNT, bucket="bucket", api_token=token, http_client=http)
        if response is None:
            verify.responses.append(_verified())
        R2ObjectStore(account_id=ACCOUNT, bucket="bucket", api_token=token, http_client=http)
    assert len(verify.requests) == (len(first) or 1) + 1
