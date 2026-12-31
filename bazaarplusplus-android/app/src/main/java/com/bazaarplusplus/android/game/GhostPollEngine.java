package com.bazaarplusplus.android.game;

import org.json.JSONException;
import org.json.JSONObject;

import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.io.UnsupportedEncodingException;
import java.net.HttpURLConnection;
import java.net.URI;
import java.net.URL;
import java.net.URLEncoder;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;
import java.security.SecureRandom;
import java.time.Instant;
import java.time.ZoneOffset;
import java.time.format.DateTimeFormatter;
import java.util.Base64;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.regex.Pattern;

/**
 * Pure HTTP + crypto + local rate-limit engine for Android Ghost Battle poll registration,
 * revocation, and single-scan background polling. Zero Android framework dependencies.
 */
final class GhostPollEngine {
    static final String DEFAULT_API_ORIGIN = "https://mod-api-v6.bazaarplusplus.com";
    static final int MAX_SCAN_WINDOWS_PER_RUN = 3;
    static final int TIMEOUT_MS = 15_000;
    static final int MAX_RESPONSE_BYTES = 64 * 1024;
    static final long NOTIFICATION_COOLDOWN_MS = 15L * 60L * 1000L;
    static final int NOTIFICATION_DAILY_CAP = 3;
    static final long RENEWAL_WINDOW_MS = 7L * 24L * 60L * 60L * 1000L;

    private static final Pattern LOCATOR_PATTERN = Pattern.compile("^[A-Za-z0-9_-]{22}$");
    private static final Pattern INSTALLATION_ID_PATTERN = Pattern.compile("^[A-Za-z0-9_-]{16,64}$");
    private static final Pattern POLL_TOKEN_PATTERN = Pattern.compile("^bppp1\\.[A-Za-z0-9_-]{43}$");
    private static final Pattern CURSOR_PATTERN = Pattern.compile("^p1\\.(0|[1-9][0-9]*)\\.[A-Za-z0-9_-]{43}$");
    private static final DateTimeFormatter UTC_DAY = DateTimeFormatter.ofPattern("yyyy-MM-dd")
            .withZone(ZoneOffset.UTC);
    private static final SecureRandom RNG = new SecureRandom();
    private static final char[] HEX = "0123456789abcdef".toCharArray();

    enum OutcomeKind {
        OK,
        UNAUTHORIZED,
        CURSOR_INVALID,
        RETRYABLE_ERROR,
        STOPPED
    }

    enum RegisterKind {
        REGISTERED,
        CONFLICT_OTHER_DEVICE,
        STALE_RENEWAL,
        RETRYABLE_CONFLICT,
        REJECTED_NON_RETRYABLE,
        RETRYABLE_ERROR,
        STOPPED
    }

    enum RevokeKind {
        REVOKED,
        RETRYABLE_ERROR,
        STOPPED
    }

    static final class CandidateItem {
        final String locator;
        final long seq;
        final long createdAtMs;
        final long expiresAtMs;

        CandidateItem(String locator, long seq, long createdAtMs, long expiresAtMs) {
            this.locator = locator;
            this.seq = seq;
            this.createdAtMs = createdAtMs;
            this.expiresAtMs = expiresAtMs;
        }
    }

    static final class PollRunResult {
        final OutcomeKind kind;
        final String nextCursor;
        final CandidateItem newestCandidate;
        final boolean hasMore;
        final int windowsFetched;
        final int statusCode;

        PollRunResult(
                OutcomeKind kind,
                String nextCursor,
                CandidateItem newestCandidate,
                boolean hasMore,
                int windowsFetched,
                int statusCode) {
            this.kind = kind;
            this.nextCursor = nextCursor;
            this.newestCandidate = newestCandidate;
            this.hasMore = hasMore;
            this.windowsFetched = windowsFetched;
            this.statusCode = statusCode;
        }
    }

    static final class RegisterRequest {
        final String gameAccountId;
        final String gameToken;
        final String authProvider;
        final String platform;
        final String flavor;
        final String installationId;
        final String revokeHash;
        final boolean replace;
        final String expectedGeneration;

        RegisterRequest(
                String gameAccountId,
                String gameToken,
                String authProvider,
                String platform,
                String flavor,
                String installationId,
                String revokeHash,
                boolean replace,
                String expectedGeneration) {
            this.gameAccountId = gameAccountId;
            this.gameToken = gameToken;
            this.authProvider = authProvider;
            this.platform = platform;
            this.flavor = flavor;
            this.installationId = installationId;
            this.revokeHash = revokeHash;
            this.replace = replace;
            this.expectedGeneration = expectedGeneration;
        }
    }

    static final class RegisterResult {
        final RegisterKind kind;
        final String pollToken;
        final String generation;
        final int registrationVersion;
        final long expiresAtMs;
        final int pollIntervalSeconds;
        final String initialCursor;
        final String errorCode;
        final int statusCode;
        final int retryAfterSeconds;

        private RegisterResult(
                RegisterKind kind,
                String pollToken,
                String generation,
                int registrationVersion,
                long expiresAtMs,
                int pollIntervalSeconds,
                String initialCursor,
                String errorCode,
                int statusCode,
                int retryAfterSeconds) {
            this.kind = kind;
            this.pollToken = pollToken;
            this.generation = generation;
            this.registrationVersion = registrationVersion;
            this.expiresAtMs = expiresAtMs;
            this.pollIntervalSeconds = pollIntervalSeconds;
            this.initialCursor = initialCursor;
            this.errorCode = errorCode;
            this.statusCode = statusCode;
            this.retryAfterSeconds = retryAfterSeconds;
        }

        static RegisterResult registered(
                String pollToken,
                String generation,
                int registrationVersion,
                long expiresAtMs,
                int pollIntervalSeconds,
                String initialCursor) {
            return new RegisterResult(RegisterKind.REGISTERED, pollToken, generation,
                    registrationVersion, expiresAtMs, pollIntervalSeconds, initialCursor,
                    null, 200, 0);
        }

        static RegisterResult failure(
                RegisterKind kind,
                String errorCode,
                int statusCode,
                int retryAfterSeconds) {
            return new RegisterResult(kind, null, null, 0, 0L, 900, null,
                    errorCode, statusCode, retryAfterSeconds);
        }
    }

    static final class RevokeResult {
        final RevokeKind kind;
        final int statusCode;
        final int retryAfterSeconds;

        RevokeResult(RevokeKind kind, int statusCode, int retryAfterSeconds) {
            this.kind = kind;
            this.statusCode = statusCode;
            this.retryAfterSeconds = retryAfterSeconds;
        }
    }

    static final class HttpResponse {
        final int statusCode;
        final String body;
        final int retryAfterSeconds;

        HttpResponse(int statusCode, String body) {
            this(statusCode, body, 0);
        }

        HttpResponse(int statusCode, String body, int retryAfterSeconds) {
            this.statusCode = statusCode;
            this.body = body == null ? "" : body;
            this.retryAfterSeconds = Math.max(0, retryAfterSeconds);
        }
    }

    interface Transport {
        HttpResponse request(
                String method,
                String url,
                String bearerToken,
                String jsonBody,
                AtomicBoolean stopped) throws IOException;

        default void cancel() {}
    }

    static final class UrlConnectionTransport implements Transport {
        interface ConnectionFactory {
            HttpURLConnection open(String url) throws IOException;
        }

        private final ConnectionFactory connectionFactory;
        private final Object cancelLock = new Object();
        private HttpURLConnection active;
        private boolean cancelled;

        UrlConnectionTransport() {
            this(url -> (HttpURLConnection) new URL(url).openConnection());
        }

        UrlConnectionTransport(ConnectionFactory connectionFactory) {
            this.connectionFactory = connectionFactory;
        }

        @Override
        public void cancel() {
            HttpURLConnection conn;
            synchronized (cancelLock) {
                cancelled = true;
                conn = active;
            }
            if (conn != null) {
                try {
                    conn.disconnect();
                } catch (Exception ignored) {
                }
            }
        }

        private void throwIfStopped(AtomicBoolean stopped) throws IOException {
            if (stopped.get()) {
                throw new IOException("stopped");
            }
            synchronized (cancelLock) {
                if (cancelled) {
                    throw new IOException("stopped");
                }
            }
        }

        @Override
        public HttpResponse request(
                String method,
                String url,
                String bearerToken,
                String jsonBody,
                AtomicBoolean stopped) throws IOException {
            throwIfStopped(stopped);
            HttpURLConnection conn = connectionFactory.open(url);
            synchronized (cancelLock) {
                if (cancelled || stopped.get()) {
                    try {
                        conn.disconnect();
                    } catch (Exception ignored) {
                    }
                    throw new IOException("stopped");
                }
                active = conn;
            }
            try {
                conn.setRequestMethod(method);
                conn.setInstanceFollowRedirects(false);
                conn.setConnectTimeout(TIMEOUT_MS);
                conn.setReadTimeout(TIMEOUT_MS);
                conn.setUseCaches(false);
                conn.setRequestProperty("Accept", "application/json");
                if (bearerToken != null && !bearerToken.isEmpty()) {
                    conn.setRequestProperty("Authorization", "Bearer " + bearerToken);
                }
                if (jsonBody != null) {
                    byte[] payload = jsonBody.getBytes(StandardCharsets.UTF_8);
                    conn.setDoOutput(true);
                    conn.setFixedLengthStreamingMode(payload.length);
                    conn.setRequestProperty("Content-Type", "application/json; charset=utf-8");
                    throwIfStopped(stopped);
                    try (OutputStream out = conn.getOutputStream()) {
                        throwIfStopped(stopped);
                        out.write(payload);
                    }
                }
                throwIfStopped(stopped);
                int code = conn.getResponseCode();
                int retryAfter = parseRetryAfterSeconds(conn.getHeaderField("Retry-After"));
                String body = "";
                InputStream stream = (code >= 200 && code < 300)
                        ? conn.getInputStream()
                        : conn.getErrorStream();
                if (stream != null) {
                    try (InputStream in = stream) {
                        body = new String(
                                GhostPushStore.readBounded(in, MAX_RESPONSE_BYTES),
                                StandardCharsets.UTF_8);
                    } catch (IOException e) {
                        if (code >= 200 && code < 300) {
                            throw e;
                        }
                    }
                }
                return new HttpResponse(code, body, retryAfter);
            } finally {
                synchronized (cancelLock) {
                    active = null;
                }
                conn.disconnect();
            }
        }

        private static int parseRetryAfterSeconds(String raw) {
            if (raw == null || raw.isEmpty()) return 0;
            try {
                int parsed = Integer.parseInt(raw.trim());
                return Math.max(0, Math.min(3600, parsed));
            } catch (NumberFormatException e) {
                return 0;
            }
        }
    }

    private GhostPollEngine() {}

    static boolean isValidLocator(String value) {
        return value != null && LOCATOR_PATTERN.matcher(value).matches();
    }

    static boolean isValidInstallationId(String value) {
        return value != null && INSTALLATION_ID_PATTERN.matcher(value).matches();
    }

    static boolean isValidPollToken(String value) {
        return value != null && POLL_TOKEN_PATTERN.matcher(value).matches();
    }

    static boolean isValidCursor(String value) {
        return value != null && CURSOR_PATTERN.matcher(value).matches();
    }

    static String generateInstallationId() {
        byte[] bytes = new byte[24];
        RNG.nextBytes(bytes);
        return "a" + Base64.getUrlEncoder().withoutPadding().encodeToString(bytes);
    }

    static String generateRevokeSecret() {
        byte[] bytes = new byte[32];
        RNG.nextBytes(bytes);
        return Base64.getUrlEncoder().withoutPadding().encodeToString(bytes);
    }

    static String sha256LowerHex(String input) {
        try {
            MessageDigest md = MessageDigest.getInstance("SHA-256");
            byte[] digest = md.digest(input.getBytes(StandardCharsets.UTF_8));
            char[] out = new char[digest.length * 2];
            for (int i = 0; i < digest.length; i++) {
                int v = digest[i] & 0xFF;
                out[i * 2] = HEX[v >>> 4];
                out[i * 2 + 1] = HEX[v & 0x0F];
            }
            return new String(out);
        } catch (NoSuchAlgorithmException e) {
            throw new IllegalStateException(e);
        }
    }

    static String normalizeOrigin(String overrideOrigin) {
        if (overrideOrigin == null || overrideOrigin.isEmpty()) {
            return DEFAULT_API_ORIGIN;
        }
        try {
            URI uri = URI.create(overrideOrigin);
            String scheme = uri.getScheme();
            String host = uri.getHost();
            if ("https".equalsIgnoreCase(scheme) && host != null && !host.isEmpty()) {
                return stripTrailingSlash(overrideOrigin);
            }
            if ("http".equalsIgnoreCase(scheme) && "127.0.0.1".equals(host)) {
                return stripTrailingSlash(overrideOrigin);
            }
        } catch (Exception ignored) {
        }
        return DEFAULT_API_ORIGIN;
    }

    static String utcDay(long nowMs) {
        return UTC_DAY.format(Instant.ofEpochMilli(nowMs));
    }

    static boolean canPostNotification(
            long lastNotifiedAtMs,
            String quotaUtcDay,
            int quotaCount,
            long nowMs) {
        if (lastNotifiedAtMs > 0L && nowMs - lastNotifiedAtMs < NOTIFICATION_COOLDOWN_MS) {
            return false;
        }
        String today = utcDay(nowMs);
        int usedToday = today.equals(quotaUtcDay) ? quotaCount : 0;
        return usedToday < NOTIFICATION_DAILY_CAP;
    }

    static int nextQuotaCount(String quotaUtcDay, int quotaCount, long nowMs) {
        String today = utcDay(nowMs);
        return (today.equals(quotaUtcDay) ? quotaCount : 0) + 1;
    }

    static RegisterResult registerGrant(
            Transport transport,
            String origin,
            RegisterRequest req,
            AtomicBoolean stopped) {
        if (stopped.get()) {
            return RegisterResult.failure(RegisterKind.STOPPED, "stopped", 0, 0);
        }
        if (req == null
                || req.gameAccountId == null || req.gameAccountId.trim().isEmpty()
                || req.gameToken == null || req.gameToken.trim().isEmpty()
                || !isValidInstallationId(req.installationId)
                || req.revokeHash == null || req.revokeHash.length() != 64) {
            return RegisterResult.failure(
                    RegisterKind.REJECTED_NON_RETRYABLE, "invalid_request", 400, 0);
        }
        JSONObject payload = new JSONObject();
        try {
            payload.put("game_token", req.gameToken.trim());
            payload.put("game_account_id", req.gameAccountId.trim());
            payload.put("installation_id", req.installationId);
            payload.put("revoke_hash", req.revokeHash);
            if ("legacy".equals(req.authProvider)) {
                payload.put("auth_provider", "legacy");
                if (req.platform != null && !req.platform.trim().isEmpty()) {
                    payload.put("platform", req.platform.trim());
                }
                if (req.flavor != null && !req.flavor.trim().isEmpty()) {
                    payload.put("flavor", req.flavor.trim());
                }
            } else {
                payload.put("auth_provider", "sdk");
            }
            if (req.expectedGeneration != null && !req.expectedGeneration.isEmpty()) {
                payload.put("expected_generation", req.expectedGeneration);
            } else if (req.replace) {
                payload.put("replace", true);
            }
        } catch (JSONException e) {
            return RegisterResult.failure(
                    RegisterKind.REJECTED_NON_RETRYABLE, "invalid_request", 400, 0);
        }

        String url = normalizeOrigin(origin) + "/push/poll/register";
        HttpResponse response;
        try {
            response = transport.request("POST", url, null, payload.toString(), stopped);
        } catch (IOException e) {
            if (stopped.get()) {
                return RegisterResult.failure(RegisterKind.STOPPED, "stopped", 0, 0);
            }
            return RegisterResult.failure(RegisterKind.RETRYABLE_ERROR, "transport_error", 0, 0);
        }
        if (stopped.get()) {
            return RegisterResult.failure(RegisterKind.STOPPED, "stopped", response.statusCode, 0);
        }

        if (response.statusCode == HttpURLConnection.HTTP_OK) {
            try {
                JSONObject body = new JSONObject(response.body);
                String pollToken = body.optString("poll_token", "");
                String generation = body.optString("generation", "");
                int version = body.optInt("registration_version", 0);
                long expiresAtMs = body.optLong("expires_at_ms", 0L);
                int intervalSeconds = body.optInt("poll_interval_seconds", 900);
                String initialCursor = body.optString("initial_cursor", "");
                if (!isValidPollToken(pollToken)
                        || !isValidLocator(generation)
                        || version < 1
                        || expiresAtMs <= 0L
                        || !isValidCursor(initialCursor)) {
                    return RegisterResult.failure(
                            RegisterKind.RETRYABLE_ERROR, "invalid_response", 200, 0);
                }
                return RegisterResult.registered(
                        pollToken, generation, version, expiresAtMs, intervalSeconds, initialCursor);
            } catch (JSONException e) {
                return RegisterResult.failure(
                        RegisterKind.RETRYABLE_ERROR, "invalid_response", 200, 0);
            }
        }

        String errorCode = parseErrorCode(response.body);
        String reason = parseErrorReason(response.body);
        if (response.statusCode == HttpURLConnection.HTTP_CONFLICT) {
            if ("stale_renewal".equals(reason)) {
                return RegisterResult.failure(
                        RegisterKind.STALE_RENEWAL, errorCode, 409, response.retryAfterSeconds);
            }
            if ("other_device_active".equals(reason)) {
                return RegisterResult.failure(
                        RegisterKind.CONFLICT_OTHER_DEVICE, errorCode, 409, response.retryAfterSeconds);
            }
            if ("account_mismatch".equals(errorCode)) {
                return RegisterResult.failure(
                        RegisterKind.REJECTED_NON_RETRYABLE, errorCode, 409, response.retryAfterSeconds);
            }
            return RegisterResult.failure(
                    RegisterKind.RETRYABLE_CONFLICT, errorCode, 409, response.retryAfterSeconds);
        }
        if (response.statusCode == HttpURLConnection.HTTP_BAD_REQUEST
                || response.statusCode == HttpURLConnection.HTTP_UNAUTHORIZED
                || response.statusCode == HttpURLConnection.HTTP_FORBIDDEN) {
            return RegisterResult.failure(
                    RegisterKind.REJECTED_NON_RETRYABLE,
                    errorCode,
                    response.statusCode,
                    response.retryAfterSeconds);
        }
        return RegisterResult.failure(
                RegisterKind.RETRYABLE_ERROR,
                errorCode,
                response.statusCode,
                response.retryAfterSeconds);
    }

    static RevokeResult revokeByDeviceSecret(
            Transport transport,
            String origin,
            String installationId,
            String generation,
            String revokeSecret,
            AtomicBoolean stopped) {
        if (stopped.get()) {
            return new RevokeResult(RevokeKind.STOPPED, 0, 0);
        }
        boolean hasGeneration = generation != null && !generation.isEmpty();
        if (!isValidInstallationId(installationId)
                || (hasGeneration && !isValidLocator(generation))
                || revokeSecret == null
                || revokeSecret.length() < 32
                || revokeSecret.length() > 128) {
            // Unusable revoke material cannot succeed on retry; drop locally.
            return new RevokeResult(RevokeKind.REVOKED, 400, 0);
        }
        JSONObject payload = new JSONObject();
        try {
            payload.put("installation_id", installationId);
            if (hasGeneration) {
                payload.put("generation", generation);
            }
            payload.put("revoke_secret", revokeSecret);
        } catch (JSONException e) {
            return new RevokeResult(RevokeKind.REVOKED, 400, 0);
        }

        String url = normalizeOrigin(origin) + "/push/poll/register";
        HttpResponse response;
        try {
            response = transport.request("DELETE", url, null, payload.toString(), stopped);
        } catch (IOException e) {
            if (stopped.get()) {
                return new RevokeResult(RevokeKind.STOPPED, 0, 0);
            }
            return new RevokeResult(RevokeKind.RETRYABLE_ERROR, 0, 0);
        }
        if (stopped.get()) {
            return new RevokeResult(RevokeKind.STOPPED, response.statusCode, 0);
        }
        if (response.statusCode == HttpURLConnection.HTTP_NO_CONTENT
                || response.statusCode == HttpURLConnection.HTTP_OK) {
            return new RevokeResult(RevokeKind.REVOKED, response.statusCode, 0);
        }
        return new RevokeResult(
                RevokeKind.RETRYABLE_ERROR, response.statusCode, response.retryAfterSeconds);
    }

    static PollRunResult poll(
            Transport transport,
            String origin,
            String bearerToken,
            String initialCursor,
            long nowMs,
            AtomicBoolean stopped) {
        if (!isValidPollToken(bearerToken) || !isValidCursor(initialCursor)) {
            return new PollRunResult(OutcomeKind.UNAUTHORIZED, initialCursor, null, false, 0, 401);
        }
        String normalizedOrigin = normalizeOrigin(origin);
        String cursor = initialCursor;
        CandidateItem newest = null;
        boolean hasMore = false;
        int windows = 0;

        for (int window = 0; window < MAX_SCAN_WINDOWS_PER_RUN; window++) {
            if (stopped.get()) {
                return new PollRunResult(OutcomeKind.STOPPED, cursor, newest, hasMore, windows, 0);
            }
            String url = normalizedOrigin + "/ghost-battles/inbox/poll?after="
                    + encodeQueryValue(cursor);
            HttpResponse response;
            try {
                response = transport.request("GET", url, bearerToken, null, stopped);
            } catch (IOException e) {
                if (stopped.get()) {
                    return new PollRunResult(OutcomeKind.STOPPED, cursor, newest, hasMore, windows, 0);
                }
                if (windows > 0) {
                    return new PollRunResult(OutcomeKind.OK, cursor, newest, true, windows, 0);
                }
                return new PollRunResult(OutcomeKind.RETRYABLE_ERROR, cursor, null, false, 0, 0);
            }
            if (stopped.get()) {
                return new PollRunResult(
                        OutcomeKind.STOPPED, cursor, newest, hasMore, windows, response.statusCode);
            }
            if (response.statusCode == HttpURLConnection.HTTP_UNAUTHORIZED) {
                return new PollRunResult(OutcomeKind.UNAUTHORIZED, cursor, null, false, windows, 401);
            }
            if (response.statusCode == HttpURLConnection.HTTP_BAD_REQUEST) {
                return new PollRunResult(OutcomeKind.CURSOR_INVALID, cursor, null, false, windows, 400);
            }
            if (response.statusCode != HttpURLConnection.HTTP_OK) {
                if (windows > 0) {
                    return new PollRunResult(
                            OutcomeKind.OK, cursor, newest, true, windows, response.statusCode);
                }
                return new PollRunResult(
                        OutcomeKind.RETRYABLE_ERROR, cursor, null, false, 0, response.statusCode);
            }
            try {
                JSONObject json = new JSONObject(response.body);
                String nextCursor = json.optString("next_cursor", "");
                if (!isValidCursor(nextCursor)) {
                    return new PollRunResult(OutcomeKind.RETRYABLE_ERROR, cursor, newest, false, windows, 200);
                }
                if (!json.isNull("latest")) {
                    JSONObject item = json.optJSONObject("latest");
                    if (item == null) {
                        return new PollRunResult(
                                OutcomeKind.RETRYABLE_ERROR, cursor, newest, false, windows, 200);
                    }
                    String locator = item.optString("id", "");
                    long seq = item.optLong("seq", 0L);
                    long createdAtMs = item.optLong("created_at_ms", 0L);
                    long expiresAtMs = item.optLong("expires_at_ms", 0L);
                    if (isValidLocator(locator) && seq > 0L && expiresAtMs > nowMs) {
                        if (newest == null || seq >= newest.seq) {
                            newest = new CandidateItem(locator, seq, createdAtMs, expiresAtMs);
                        }
                    }
                }
                boolean windowHasMore = json.optBoolean("has_more", false);
                windows++;
                boolean cursorAdvanced = !nextCursor.equals(cursor);
                cursor = nextCursor;
                hasMore = windowHasMore;
                if (!windowHasMore || !cursorAdvanced) {
                    break;
                }
            } catch (JSONException e) {
                return new PollRunResult(OutcomeKind.RETRYABLE_ERROR, cursor, newest, false, windows, 200);
            }
        }
        return new PollRunResult(OutcomeKind.OK, cursor, newest, hasMore, windows, 200);
    }

    private static String parseErrorCode(String body) {
        if (body == null || body.isEmpty()) return "http_error";
        try {
            JSONObject err = new JSONObject(body).optJSONObject("error");
            if (err != null) {
                String code = err.optString("code", "");
                if (!code.isEmpty()) return code;
            }
        } catch (JSONException ignored) {
        }
        return "http_error";
    }

    private static String parseErrorReason(String body) {
        if (body == null || body.isEmpty()) return "";
        try {
            JSONObject err = new JSONObject(body).optJSONObject("error");
            if (err != null) {
                JSONObject details = err.optJSONObject("details");
                if (details != null) {
                    return details.optString("reason", "");
                }
            }
        } catch (JSONException ignored) {
        }
        return "";
    }

    private static String encodeQueryValue(String value) {
        try {
            return URLEncoder.encode(value, StandardCharsets.UTF_8.name());
        } catch (UnsupportedEncodingException e) {
            throw new IllegalStateException(e);
        }
    }

    private static String stripTrailingSlash(String value) {
        int end = value.length();
        while (end > 0 && value.charAt(end - 1) == '/') {
            end--;
        }
        return value.substring(0, end);
    }
}
