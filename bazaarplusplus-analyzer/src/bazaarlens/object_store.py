import hashlib
import hmac
import re
import time
from dataclasses import dataclass
from datetime import UTC, datetime
from email.utils import parsedate_to_datetime
from pathlib import PurePosixPath
from typing import Protocol
from urllib.parse import quote

import httpx

METRICS_BUCKET = "bazaarplusplus-public"
METRICS_PREFIX = "metrics/v6"

CLOUDFLARE_API = "https://api.cloudflare.com/client/v4"
_ACCOUNT_ID = re.compile(r"[0-9a-fA-F]{32}")
_TOKEN_ID = re.compile(r"[0-9a-f]{32}")
_BUCKET = re.compile(r"[a-z0-9][a-z0-9-]*[a-z0-9]")
_verified_token_ids: dict[str, str] = {}


class ObjectStoreError(RuntimeError):
    """An object-store request failed or returned inconsistent metadata."""


def _verify_token(token: str, account_id: str, client: httpx.Client | None) -> str:
    url = f"{CLOUDFLARE_API}/accounts/{account_id}/tokens/verify"

    def request(http: httpx.Client) -> httpx.Response:
        return http.get(url, headers={"Authorization": f"Bearer {token}"}, timeout=30.0)

    try:
        if client is not None:
            response = request(client)
        else:
            with httpx.Client() as http:
                response = request(http)
    except httpx.HTTPError as error:
        raise ObjectStoreError("Cloudflare token verification failed") from error
    try:
        body = response.json()
    except ValueError:
        body = None
    if response.status_code != 200 or not isinstance(body, dict) or body.get("success") is not True:
        raise ObjectStoreError(
            f"Cloudflare rejected CLOUDFLARE_API_TOKEN: HTTP {response.status_code}; "
            "it must be an Account API Token of CLOUDFLARE_ACCOUNT_ID"
        )
    result = body.get("result") or {}
    token_id = result.get("id")
    status = result.get("status")
    if not isinstance(token_id, str) or _TOKEN_ID.fullmatch(token_id) is None:
        raise ObjectStoreError("Cloudflare token verification returned no token id")
    if status != "active":
        raise ObjectStoreError(f"CLOUDFLARE_API_TOKEN is {status}, not active")
    return token_id


def derive_s3_credentials(
    api_token: str,
    *,
    account_id: str,
    client: httpx.Client | None = None,
) -> tuple[str, str]:
    """R2 uses the verified Account API Token ID and SHA-256 of the token as its S3 credentials."""
    token = api_token.strip()
    if not token:
        raise ValueError("CLOUDFLARE_API_TOKEN is empty")
    if _ACCOUNT_ID.fullmatch(account_id) is None:
        raise ValueError("CLOUDFLARE_ACCOUNT_ID must be the 32-character hexadecimal account id")
    account = account_id.lower()
    secret = hashlib.sha256(token.encode()).hexdigest()
    cache_key = f"{account}:{secret}"
    access_key_id = _verified_token_ids.get(cache_key)
    if access_key_id is None:
        access_key_id = _verify_token(token, account, client)
        _verified_token_ids[cache_key] = access_key_id
    return access_key_id, secret


@dataclass(frozen=True, slots=True)
class ObjectStat:
    key: str
    # Objects written outside this adapter can lack digest metadata and will be replaced.
    sha256: str | None
    bytes: int
    cache_control: str
    content_type: str
    last_modified: datetime


@dataclass(frozen=True, slots=True)
class StoredObject:
    body: bytes
    stat: ObjectStat


class ObjectStore(Protocol):
    def stat(self, key: str) -> ObjectStat | None: ...

    def get(self, key: str) -> StoredObject | None: ...

    def put(
        self,
        key: str,
        body: bytes,
        *,
        cache_control: str,
        content_type: str = "application/octet-stream",
    ) -> None: ...


class R2ObjectStore:
    def __init__(
        self,
        *,
        account_id: str,
        bucket: str,
        api_token: str,
        prefix: str = "",
        http_client: httpx.Client | None = None,
    ) -> None:
        if not all((account_id, bucket, api_token)):
            raise ValueError("Complete R2 configuration is required")
        if _ACCOUNT_ID.fullmatch(account_id) is None:
            raise ValueError(
                "CLOUDFLARE_ACCOUNT_ID must be the 32-character hexadecimal account id"
            )
        if _BUCKET.fullmatch(bucket) is None:
            raise ValueError("Invalid R2 bucket")
        if prefix:
            _safe_key(prefix)
        self._credentials = derive_s3_credentials(
            api_token, account_id=account_id, client=http_client
        )
        self.bucket = bucket
        self._prefix = f"{prefix}/" if prefix else ""
        self._host = f"{account_id.lower()}.r2.cloudflarestorage.com"
        self._client = http_client or httpx.Client()

    def _request(self, method: str, key: str, body: bytes = b"", **metadata: str) -> httpx.Response:
        _safe_key(key)
        path = quote(f"/{self.bucket}/{self._prefix}{key}")
        digest = hashlib.sha256(body).hexdigest()
        headers = {"host": self._host, "x-amz-content-sha256": digest, **metadata}
        if method == "PUT":
            headers["x-amz-meta-sha256"] = digest
        for attempt in range(3):
            headers["x-amz-date"] = datetime.now(UTC).strftime("%Y%m%dT%H%M%SZ")
            authorization = _authorization(method, path, headers, *self._credentials)
            try:
                response = self._client.request(
                    method,
                    f"https://{self._host}{path}",
                    content=body,
                    headers={
                        **headers,
                        "authorization": authorization,
                        "accept-encoding": "identity",
                    },
                    timeout=60.0,
                )
                if response.status_code == 404 and method != "PUT":
                    return response
                response.raise_for_status()
                return response
            except httpx.HTTPError as error:
                if attempt == 2 or (
                    isinstance(error, httpx.HTTPStatusError)
                    and error.response.status_code not in {429, 500, 502, 503, 504}
                ):
                    operation = "stat" if method == "HEAD" else method.lower()
                    raise ObjectStoreError(f"R2 {operation} failed: {key}") from error
                time.sleep(2**attempt)
        raise AssertionError("unreachable")

    def stat(self, key: str) -> ObjectStat | None:
        response = self._request("HEAD", key)
        return None if response.status_code == 404 else _r2_stat(key, response.headers)

    def get(self, key: str) -> StoredObject | None:
        response = self._request("GET", key)
        if response.status_code == 404:
            return None
        body = response.content
        return StoredObject(body, _r2_stat(key, response.headers, body=body))

    def put(
        self,
        key: str,
        body: bytes,
        *,
        cache_control: str,
        content_type: str = "application/octet-stream",
    ) -> None:
        self._request(
            "PUT", key, body, **{"cache-control": cache_control, "content-type": content_type}
        )


def _canonical_request(method: str, path: str, headers: dict[str, str]) -> tuple[str, str]:
    # S3 signs the already escaped path verbatim. These operations have no query string.
    names = sorted(headers)
    signed = ";".join(names)
    fields = "".join(f"{name}:{' '.join(headers[name].split())}\n" for name in names)
    return f"{method}\n{path}\n\n{fields}\n{signed}\n{headers['x-amz-content-sha256']}", signed


def _authorization(
    method: str, path: str, headers: dict[str, str], access: str, secret: str, region: str = "auto"
) -> str:
    canonical, signed = _canonical_request(method, path, headers)
    timestamp = headers["x-amz-date"]
    scope = (timestamp[:8], region, "s3", "aws4_request")
    credential_scope = "/".join(scope)
    digest = hashlib.sha256(canonical.encode()).hexdigest()
    message = f"AWS4-HMAC-SHA256\n{timestamp}\n{credential_scope}\n{digest}"
    key = f"AWS4{secret}".encode()
    for part in scope:
        key = hmac.digest(key, part.encode(), "sha256")
    signature = hmac.digest(key, message.encode(), "sha256").hex()
    return (
        f"AWS4-HMAC-SHA256 Credential={access}/{credential_scope}, "
        f"SignedHeaders={signed}, Signature={signature}"
    )


def _r2_stat(key: str, headers: httpx.Headers, *, body: bytes | None = None) -> ObjectStat:
    try:
        size = int(headers["content-length"])
        cache_control = headers["cache-control"]
        content_type = headers["content-type"]
        modified = parsedate_to_datetime(headers["last-modified"])
    except (KeyError, ValueError) as error:
        raise ObjectStoreError(f"R2 metadata is incomplete: {key}") from error
    digest = headers.get("x-amz-meta-sha256")
    if body is not None:
        actual = hashlib.sha256(body).hexdigest()
        if size != len(body) or (digest is not None and digest != actual):
            raise ObjectStoreError(f"R2 object metadata differs from bytes: {key}")
        digest = actual
    if digest is not None and (not isinstance(digest, str) or len(digest) != 64):
        raise ObjectStoreError(f"R2 object sha256 metadata is malformed: {key}")
    if modified.tzinfo is None:
        modified = modified.replace(tzinfo=UTC)
    return ObjectStat(key, digest, size, cache_control, content_type, modified.astimezone(UTC))


def _safe_key(key: str) -> PurePosixPath:
    if not isinstance(key, str) or not key or "\\" in key:
        raise ValueError("Object key is invalid")
    value = PurePosixPath(key)
    if value.is_absolute() or any(part in {"", ".", ".."} for part in value.parts):
        raise ValueError("Object key is invalid")
    return value
