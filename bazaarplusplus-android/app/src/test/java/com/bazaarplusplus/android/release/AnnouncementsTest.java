package com.bazaarplusplus.android.release;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertNotNull;
import static org.junit.Assert.assertNull;
import static org.junit.Assert.assertTrue;

import org.json.JSONArray;
import org.json.JSONObject;
import org.junit.Test;

import java.io.ByteArrayInputStream;
import java.io.File;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.time.Instant;
import java.util.List;
import java.util.Set;

public class AnnouncementsTest {
    private static final Instant NOW = Instant.parse("2027-01-02T15:00:00Z");

    private static JSONObject text(String en) throws Exception {
        return new JSONObject().put("zh", "维护").put("en", en);
    }

    private static JSONObject notice(String id, String severity) throws Exception {
        return new JSONObject().put("platforms", new JSONArray().put("android").put("windows"))
                .put("id", id).put("severity", severity).put("dismissible", true)
                .put("title", text("Maintenance")).put("body", text("Later"));
    }

    private static JSONObject release(String version, String platform) throws Exception {
        return new JSONObject().put("platforms", new JSONArray().put(platform))
                .put("version", version).put("publishedAt", "2027-01-02").put("headline", text("Highlight"))
                .put("sections", new JSONObject()
                        .put("added", new JSONArray().put(text("Shared"))
                                .put(text("Mac").put("platforms", new JSONArray().put("macos"))))
                        .put("fixed", new JSONArray().put(text("Phone").put("platforms", new JSONArray().put("android"))))
                        .put("improved", new JSONArray().put(text("Other").put("platforms", new JSONArray().put("ios")))));
    }

    private static JSONObject root(JSONObject... notices) throws Exception {
        return new JSONObject().put("schemaVersion", 1).put("updatedAt", NOW.toString())
                .put("notices", new JSONArray(notices)).put("releases", new JSONArray());
    }

    private static Announcements.Feed parse(JSONObject json) {
        Announcements.Feed feed = Announcements.parse(json.toString());
        assertNotNull(feed);
        return feed;
    }

    @Test public void chineseOnlyTextFallsBackInEnglishAndRejectsNumbers() throws Exception {
        JSONObject title = new JSONObject().put("zh", "维护");
        JSONObject n = notice("a", "info").put("title", title)
                .put("body", new JSONObject().put("zh", "稍后").put("en", JSONObject.NULL));
        JSONObject r = release("6.10.2", "android").put("headline", new JSONObject().put("zh", "改进"))
                .put("sections", new JSONObject().put("added", new JSONArray().put(new JSONObject().put("zh", "登录"))));
        JSONObject json = root(n).put("releases", new JSONArray().put(r));
        Announcements.Feed feed = parse(json);
        Announcements.Notice notice = feed.notices().get(0);
        Announcements.Release release = feed.releasesForAndroid().get(0);
        assertEquals("维护", Announcements.resolveText(notice.title(), false));
        assertEquals("稍后", Announcements.resolveText(notice.body(), false));
        assertEquals("改进", Announcements.resolveText(release.headline(), false));
        assertEquals("登录", Announcements.resolveText(release.added().get(0).text(), false));
        title.put("en", 123);
        assertNull(Announcements.parse(json.toString()));
    }

    @Test public void optionalHeadlineAndNullableSectionsKeepSharedBullets() throws Exception {
        JSONObject r = release("6.10.2", "android").put("sections", new JSONObject()
                .put("fixed", JSONObject.NULL)
                .put("added", new JSONArray().put(text("Shared").put("platforms", JSONObject.NULL))));
        r.remove("headline");
        JSONObject json = root().put("releases", new JSONArray().put(r));
        assertNull(parse(json).releasesForAndroid().get(0).headline());
        r.put("headline", JSONObject.NULL);
        Announcements.Release release = parse(json).releasesForAndroid().get(0);
        assertNull(release.headline());
        assertTrue(release.fixed().isEmpty());
        assertEquals("Shared", release.added().get(0).text().en());
    }

    @Test public void timestampsRespectOffsetsAcrossMidnight() throws Exception {
        JSONObject n = notice("a", "warn").put("startsAt", "2027-01-02T23:00:00+08:00")
                .put("expiresAt", "2027-01-03T01:30:00+08:00");
        Announcements.Notice parsed = parse(root(n).put("updatedAt", "2027-01-02T22:15:00+08:00")).notices().get(0);
        assertEquals(NOW, parsed.start());
        assertEquals(Instant.parse("2027-01-02T17:30:00Z"), parsed.expiry());
    }

    @Test public void cacheSurvivesOfflineAndRejectedResponses() throws Exception {
        File file = Files.createTempFile("announcements", ".json").toFile();
        try {
            Download.Source offline = () -> { throw new IOException("offline"); };
            assertNull(AnnouncementCache.load(offline, file));
            String json = root(notice("cached", "urgent")).toString();
            Download.Source fresh = () -> new ByteArrayInputStream(json.getBytes(StandardCharsets.UTF_8));
            assertEquals("cached", AnnouncementCache.load(fresh, file).notices().get(0).id());
            for (String bad : List.of("{", root().put("schemaVersion", 2).toString())) {
                Download.Source rejected = () -> new ByteArrayInputStream(bad.getBytes(StandardCharsets.UTF_8));
                assertEquals("cached", AnnouncementCache.load(rejected, file).notices().get(0).id());
            }
            assertEquals("cached", AnnouncementCache.load(offline, file).notices().get(0).id());
        } finally {
            Files.deleteIfExists(file.toPath());
        }
    }

    @Test public void originAndMalformedDocuments() throws Exception {
        assertEquals("https://cdn.bazaarplusplus.com/installer/latest/announcements.json",
                ReleaseOrigin.PUBLIC.announcementsUrl());
        assertEquals("https://mirror.test/base/latest/announcements.json",
                new ReleaseOrigin("https://mirror.test/base/").announcementsUrl());
        assertNull(Announcements.parse(null));
        assertNull(Announcements.parse("{"));
        assertNull(Announcements.parse(root() + " trailing"));
        assertNull(Announcements.parse(root().put("schemaVersion", "1").toString()));
        assertNull(Announcements.parse(root().put("schemaVersion", 2).toString()));
        assertNull(Announcements.parse(root().put("updatedAt", "yesterday").toString()));
        assertNull(Announcements.parse(root().put("releases", new JSONArray().put(release("6.7", "android"))).toString()));
        for (JSONObject bad : List.of(notice("x", "error"), notice("x", "warn").put("dismissible", "true"),
                notice("x", "warn").put("minAppVersion", "06.1.2"), notice("x", "info").put("startsAt", "never"),
                notice("x", "info").put("platforms", new JSONArray().put("other")),
                notice("x", "info").put("title", new JSONObject().put("en", 3)))) {
            assertNull(Announcements.parse(root(bad).toString()));
        }
    }

    @Test public void localeAndSafeActions() throws Exception {
        JSONObject n = notice("a", "info");
        for (String url : List.of("http://example.org", "javascript:alert(1)", "file:///x", "//host",
                "https:/bad", "https:///bad", "https://bad host", "https://example.org/news")) {
            n.put("action", new JSONObject().put("url", url).put("label", text("More")));
            Announcements.Notice parsed = parse(root(n)).notices().get(0);
            if (url.equals("https://example.org/news")) {
                assertEquals(url, parsed.action().url());
                assertEquals("More", Announcements.resolveText(parsed.action().label(), false));
            } else {
                assertNull(parsed.action());
            }
            assertEquals("维护", Announcements.resolveText(parsed.title(), true));
            assertEquals("Later", Announcements.resolveText(parsed.body(), false));
        }
        assertEquals("备用", Announcements.resolveText(new Announcements.LocalizedText("备用", "  "), false));
    }

    @Test public void stablePriorityPlatformAndMandatoryDismissal() throws Exception {
        Announcements.Feed feed = parse(root(notice("a", "info"), notice("b", "warn"),
                notice("c", "urgent").put("dismissible", false), notice("d", "warn"),
                notice("e", "urgent").put("platforms", new JSONArray().put("windows")), notice("f", "info")));
        List<Announcements.Notice> active = feed.activeNotices("dev", NOW, Set.of("a", "c"));
        assertEquals(List.of("c", "b", "d", "f"), active.stream().map(Announcements.Notice::id).toList());
    }

    @Test public void inclusiveVersionBoundsAndHalfOpenTimeWindow() throws Exception {
        Announcements.Feed feed = parse(root(notice("x", "warn").put("minAppVersion", "6.9.8")
                .put("maxAppVersion", "6.10.2").put("startsAt", NOW.toString())
                .put("expiresAt", NOW.plusSeconds(1).toString())));
        for (String version : List.of("6.9.7", "6.10.3", "7.0.0", "6.9", "6.09.9", "6.10.1-dev", "")) {
            assertTrue(feed.activeNotices(version, NOW, Set.of()).isEmpty());
        }
        assertEquals(1, feed.activeNotices("6.9.8", NOW, Set.of()).size());
        assertEquals(1, feed.activeNotices("6.10.2", NOW.plusMillis(999), Set.of()).size());
        assertTrue(feed.activeNotices("6.10.1", NOW.minusMillis(1), Set.of()).isEmpty());
        assertTrue(feed.activeNotices("6.10.1", NOW.plusSeconds(1), Set.of()).isEmpty());
    }

    @Test public void releaseHistoryAndUpgradeDecisions() throws Exception {
        Announcements.Feed feed = parse(root().put("releases", new JSONArray()
                .put(release("6.9.9", "android")).put(release("6.10.3", "ios"))
                .put(release("7.0.0", "android")).put(release("6.10.2", "android"))));
        assertEquals(List.of("7.0.0", "6.10.2", "6.9.9"),
                feed.releasesForAndroid().stream().map(Announcements.Release::version).toList());
        Announcements.Release current = feed.whatsNewRelease("6.10.2", null);
        assertEquals("6.10.2", current.version());
        assertEquals(1, current.added().size());
        assertEquals("Shared", current.added().get(0).text().en());
        assertEquals("Phone", current.fixed().get(0).text().en());
        assertTrue(current.improved().isEmpty());
        assertEquals("6.10.2", Announcements.currentVersion("6.9.9", "6.10.2"));
        assertEquals("7.0.0", Announcements.currentVersion("7.0.0", "6.10.2"));
        assertEquals("6.10.2", Announcements.currentVersion("6.10.2", null));
        assertEquals(current, feed.latestEligible("6.10.5"));
        assertNull(feed.whatsNewRelease("6.10.5", null));
        assertEquals(current, feed.whatsNewRelease("6.10.5", "6.9.9"));
        for (String seen : List.of("6.10.2", "7.0.0")) assertNull(feed.whatsNewRelease("6.10.5", seen));
        assertNull(feed.whatsNewRelease("dev", null));
        assertNull(feed.whatsNewRelease("6.9.8", null));
    }
}
