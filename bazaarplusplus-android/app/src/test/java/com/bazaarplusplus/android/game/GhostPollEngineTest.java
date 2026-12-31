package com.bazaarplusplus.android.game;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertNotNull;
import static org.junit.Assert.assertNull;
import static org.junit.Assert.assertTrue;

import org.json.JSONObject;
import org.junit.Test;

import java.io.BufferedReader;
import java.io.InputStream;
import java.io.InputStreamReader;
import java.io.OutputStream;
import java.net.InetAddress;
import java.net.ServerSocket;
import java.net.Socket;
import java.nio.charset.StandardCharsets;
import java.util.Locale;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.concurrent.atomic.AtomicReference;

public final class GhostPollEngineTest {
    private static final String TOKEN = "bppp1.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private static final String C0 = "p1.0.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private static final String C1 = "p1.100.BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
    private static final String C2 = "p1.105.CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC";
    private static final String GEN = "gen0123456789abcdef012";
    private static final String LOC = "loc0123456789abcdef012";

    @Test
    public void registerGrantParsesSuccessConflictsAndRetryAfter() throws Exception {
        String installId = GhostPollEngine.generateInstallationId();
        String secret = GhostPollEngine.generateRevokeSecret();
        String hash = GhostPollEngine.sha256LowerHex(secret);
        assertTrue(GhostPollEngine.isValidInstallationId(installId));
        assertEquals(64, hash.length());

        GhostPollEngine.RegisterRequest req = new GhostPollEngine.RegisterRequest(
                "900001", "sdk-tok", "sdk", null, null, installId, hash, false, null);

        GhostPollEngine.RegisterResult ok = GhostPollEngine.registerGrant(
                (method, url, bearer, body, stopped) -> {
                    assertEquals("POST", method);
                    assertEquals("https://mod-api-v6.bazaarplusplus.com/push/poll/register", url);
                    try {
                        JSONObject sent = new JSONObject(body);
                        assertEquals("900001", sent.getString("game_account_id"));
                        assertEquals("sdk", sent.getString("auth_provider"));
                    } catch (Exception e) {
                        throw new AssertionError(e);
                    }
                    return new GhostPollEngine.HttpResponse(
                            200,
                            "{\"poll_token\":\"" + TOKEN + "\",\"generation\":\"" + GEN
                                    + "\",\"registration_version\":1,\"expires_at_ms\":1900000000000,"
                                    + "\"poll_interval_seconds\":900,\"initial_cursor\":\"" + C0 + "\"}");
                },
                null,
                req,
                new AtomicBoolean(false));
        assertEquals(GhostPollEngine.RegisterKind.REGISTERED, ok.kind);
        assertEquals(TOKEN, ok.pollToken);
        assertEquals(GEN, ok.generation);
        assertEquals(C0, ok.initialCursor);

        GhostPollEngine.RegisterResult otherDev = GhostPollEngine.registerGrant(
                (m, u, b, body, s) -> new GhostPollEngine.HttpResponse(
                        409,
                        "{\"error\":{\"code\":\"push_device_conflict\",\"details\":{\"reason\":\"other_device_active\"}}}"),
                null,
                req,
                new AtomicBoolean(false));
        assertEquals(GhostPollEngine.RegisterKind.CONFLICT_OTHER_DEVICE, otherDev.kind);

        GhostPollEngine.RegisterRequest renewReq = new GhostPollEngine.RegisterRequest(
                "900001", "sdk-tok", "sdk", null, null, installId, hash, false, GEN);
        GhostPollEngine.RegisterResult stale = GhostPollEngine.registerGrant(
                (m, u, b, body, s) -> new GhostPollEngine.HttpResponse(
                        409,
                        "{\"error\":{\"code\":\"push_device_conflict\",\"details\":{\"reason\":\"stale_renewal\"}}}"),
                null,
                renewReq,
                new AtomicBoolean(false));
        assertEquals(GhostPollEngine.RegisterKind.STALE_RENEWAL, stale.kind);

        GhostPollEngine.RegisterResult rateLimited = GhostPollEngine.registerGrant(
                (m, u, b, body, s) -> new GhostPollEngine.HttpResponse(
                        429,
                        "{\"error\":{\"code\":\"rate_limited\"}}",
                        30),
                null,
                req,
                new AtomicBoolean(false));
        assertEquals(GhostPollEngine.RegisterKind.RETRYABLE_ERROR, rateLimited.kind);
        assertEquals(30, rateLimited.retryAfterSeconds);
    }

    @Test
    public void urlConnectionTransportSupportsPostDeleteWithJsonBodyAndGetOverRealHttp() throws Exception {
        AtomicReference<String> deleteRequestLine = new AtomicReference<>();
        AtomicReference<String> deleteBody = new AtomicReference<>();
        try (ServerSocket server = new ServerSocket(0, 8, InetAddress.getByName("127.0.0.1"))) {
            Thread acceptor = new Thread(() -> {
                try {
                    for (int reqNum = 0; reqNum < 2; reqNum++) {
                        try (Socket sock = server.accept()) {
                            InputStream in = sock.getInputStream();
                            BufferedReader reader = new BufferedReader(
                                    new InputStreamReader(in, StandardCharsets.US_ASCII));
                            String reqLine = reader.readLine();
                            int contentLen = 0;
                            String line;
                            while ((line = reader.readLine()) != null && !line.isEmpty()) {
                                String lower = line.toLowerCase(Locale.ROOT);
                                if (lower.startsWith("content-length:")) {
                                    contentLen = Integer.parseInt(line.substring(15).trim());
                                }
                            }
                            char[] bodyChars = new char[contentLen];
                            int read = 0;
                            while (read < contentLen) {
                                int n = reader.read(bodyChars, read, contentLen - read);
                                if (n < 0) break;
                                read += n;
                            }
                            OutputStream out = sock.getOutputStream();
                            if (reqLine != null && reqLine.startsWith("DELETE ")) {
                                deleteRequestLine.set(reqLine);
                                deleteBody.set(new String(bodyChars, 0, read));
                                out.write("HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n"
                                        .getBytes(StandardCharsets.US_ASCII));
                            } else {
                                byte[] payload = ("{\"latest\":{\"id\":\"" + LOC + "\",\"seq\":7,"
                                        + "\"created_at_ms\":1000,\"expires_at_ms\":9000},\"next_cursor\":\"" + C1
                                        + "\",\"has_more\":false}").getBytes(StandardCharsets.UTF_8);
                                String headers = "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: "
                                        + payload.length + "\r\nConnection: close\r\n\r\n";
                                out.write(headers.getBytes(StandardCharsets.US_ASCII));
                                out.write(payload);
                            }
                            out.flush();
                        }
                    }
                } catch (Exception ignored) {
                }
            });
            acceptor.setDaemon(true);
            acceptor.start();

            String origin = "http://127.0.0.1:" + server.getLocalPort();
            GhostPollEngine.UrlConnectionTransport transport = new GhostPollEngine.UrlConnectionTransport();
            String inst = GhostPollEngine.generateInstallationId();
            String secret = GhostPollEngine.generateRevokeSecret();
            GhostPollEngine.RevokeResult rev = GhostPollEngine.revokeByDeviceSecret(
                    transport, origin, inst, GEN, secret, new AtomicBoolean(false));
            assertEquals(GhostPollEngine.RevokeKind.REVOKED, rev.kind);
            assertTrue(String.valueOf(deleteRequestLine.get()).startsWith("DELETE /push/poll/register "));
            JSONObject parsed = new JSONObject(deleteBody.get());
            assertEquals(inst, parsed.getString("installation_id"));
            assertEquals(GEN, parsed.getString("generation"));
            assertEquals(secret, parsed.getString("revoke_secret"));

            GhostPollEngine.PollRunResult poll = GhostPollEngine.poll(
                    transport, origin, TOKEN, C0, 5000L, new AtomicBoolean(false));
            assertEquals(GhostPollEngine.OutcomeKind.OK, poll.kind);
            assertEquals(1, poll.windowsFetched);
            assertNotNull(poll.newestCandidate);
            assertEquals(LOC, poll.newestCandidate.locator);
            assertEquals(C1, poll.nextCursor);
        }
    }

    @Test
    public void pollCatchesUpAcrossExpiredWindowAndStopsSingleRequestNormally() {
        AtomicInteger calls = new AtomicInteger();
        GhostPollEngine.PollRunResult res = GhostPollEngine.poll(
                (method, url, bearer, body, stopped) -> {
                    int n = calls.incrementAndGet();
                    if (n == 1) {
                        return new GhostPollEngine.HttpResponse(
                                200,
                                "{\"latest\":null,\"next_cursor\":\"" + C1 + "\",\"has_more\":true}");
                    }
                    return new GhostPollEngine.HttpResponse(
                            200,
                            "{\"latest\":{\"id\":\"" + LOC + "\",\"seq\":105,\"created_at_ms\":1000,\"expires_at_ms\":50000},"
                                    + "\"next_cursor\":\"" + C2 + "\",\"has_more\":false}");
                },
                null,
                TOKEN,
                C0,
                10_000L,
                new AtomicBoolean(false));
        assertEquals(GhostPollEngine.OutcomeKind.OK, res.kind);
        assertEquals(2, res.windowsFetched);
        assertEquals(C2, res.nextCursor);
        assertNotNull(res.newestCandidate);
        assertEquals(LOC, res.newestCandidate.locator);

        GhostPollEngine.PollRunResult unauth = GhostPollEngine.poll(
                (m, u, b, body, s) -> new GhostPollEngine.HttpResponse(401, ""),
                null, TOKEN, C0, 10_000L, new AtomicBoolean(false));
        assertEquals(GhostPollEngine.OutcomeKind.UNAUTHORIZED, unauth.kind);
        assertNull(unauth.newestCandidate);
    }

    @Test
    public void cooldownAndDailyQuotaCapEnforced() {
        long t0 = 1_785_628_800_000L;
        String day = GhostPollEngine.utcDay(t0);
        assertTrue(GhostPollEngine.canPostNotification(0L, "", 0, t0));
        assertFalse(GhostPollEngine.canPostNotification(t0, day, 1, t0 + 60_000L));
        assertTrue(GhostPollEngine.canPostNotification(
                t0, day, 2, t0 + GhostPollEngine.NOTIFICATION_COOLDOWN_MS));
        assertFalse(GhostPollEngine.canPostNotification(
                t0, day, 3, t0 + 2 * GhostPollEngine.NOTIFICATION_COOLDOWN_MS));
        assertTrue(GhostPollEngine.canPostNotification(
                t0, day, 3, t0 + 24L * 60L * 60L * 1000L));
    }
}
