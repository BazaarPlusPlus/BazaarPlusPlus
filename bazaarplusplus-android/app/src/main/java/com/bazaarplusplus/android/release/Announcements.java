package com.bazaarplusplus.android.release;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;
import org.json.JSONTokener;

import java.net.URI;
import java.time.Instant;
import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.List;
import java.util.Set;

public final class Announcements {
    private Announcements() {}

    public record LocalizedText(String zh, String en) {}
    public record Action(LocalizedText label, String url) {}
    public record Bullet(LocalizedText text) {}
    public enum Severity { URGENT, WARN, INFO }
    public record Notice(String id, Severity severity, String min, String max, Instant start, Instant expiry,
            boolean dismissible, LocalizedText title, LocalizedText body, Action action) {}
    public record Release(String version, String publishedAt, LocalizedText headline,
            List<Bullet> added, List<Bullet> fixed, List<Bullet> improved) {}

    // Platform filtering happens once at parse time. The feed is ordered newest first.
    public record Feed(List<Notice> notices, List<Release> releasesForAndroid) {
        public List<Notice> activeNotices(String appVersion, Instant now, Set<String> dismissedIds) {
            List<Notice> active = new ArrayList<>();
            for (Notice n : notices) {
                if (n.dismissible && dismissedIds.contains(n.id)) continue;
                if (n.start != null && now.isBefore(n.start)) continue;
                if (n.expiry != null && !now.isBefore(n.expiry)) continue;
                if ((n.min != null || n.max != null) && !valid(appVersion)) continue;
                if (n.min != null && compare(appVersion, n.min) < 0) continue;
                if (n.max != null && compare(appVersion, n.max) > 0) continue;
                active.add(n);
            }
            active.sort(Comparator.comparing(Notice::severity));
            return active;
        }

        public Release latestEligible(String currentVersion) {
            if (!valid(currentVersion)) return null;
            for (Release r : releasesForAndroid) {
                if (compare(r.version, currentVersion) <= 0) return r;
            }
            return null;
        }

        public Release whatsNewRelease(String currentVersion, String lastSeenVersion) {
            Release latest = latestEligible(currentVersion);
            if (latest == null) return null;
            if (!valid(lastSeenVersion)) return latest.version.equals(currentVersion) ? latest : null;
            return compare(latest.version, lastSeenVersion) > 0 ? latest : null;
        }
    }

    public static String resolveText(LocalizedText text, boolean isChinese) {
        return isChinese || text.en.trim().isEmpty() ? text.zh : text.en;
    }

    public static String currentVersion(String app, String mods) {
        return valid(mods) && (!valid(app) || compare(mods, app) > 0) ? mods : app;
    }

    private static boolean valid(String version) {
        return version != null && StrictJson.VERSION.matcher(version).matches();
    }

    private static int compare(String a, String b) {
        String[] left = a.split("\\.");
        String[] right = b.split("\\.");
        for (int i = 0; i < 3; i++) {
            int length = left[i].length() - right[i].length();
            if (length != 0) return length;
            int order = left[i].compareTo(right[i]);
            if (order != 0) return order;
        }
        return 0;
    }

    public static Feed parse(String json) {
        if (json == null) return null;
        try {
            JSONTokener input = new JSONTokener(json);
            JSONObject root = new JSONObject(input);
            if (input.nextClean() != 0 || StrictJson.integer(root, "schemaVersion") != 1) return null;
            OffsetDateTime.parse(StrictJson.string(root, "updatedAt")).toInstant();
            List<Notice> notices = new ArrayList<>();
            JSONArray items = root.getJSONArray("notices");
            for (int i = 0; i < items.length(); i++) {
                JSONObject n = items.getJSONObject(i);
                Severity severity = switch (StrictJson.string(n, "severity")) {
                    case "urgent" -> Severity.URGENT;
                    case "warn" -> Severity.WARN;
                    case "info" -> Severity.INFO;
                    default -> throw new MalformedReleaseException("severity");
                };
                Notice notice = new Notice(StrictJson.string(n, "id"), severity,
                        n.isNull("minAppVersion") ? null : StrictJson.version(n, "minAppVersion"),
                        n.isNull("maxAppVersion") ? null : StrictJson.version(n, "maxAppVersion"),
                        n.isNull("startsAt") ? null : OffsetDateTime.parse(StrictJson.string(n, "startsAt")).toInstant(),
                        n.isNull("expiresAt") ? null : OffsetDateTime.parse(StrictJson.string(n, "expiresAt")).toInstant(),
                        StrictJson.bool(n, "dismissible"), text(n.getJSONObject("title")),
                        text(n.getJSONObject("body")), action(n));
                if (android(n)) notices.add(notice);
            }
            List<Release> releases = new ArrayList<>();
            JSONArray history = root.getJSONArray("releases");
            for (int i = 0; i < history.length(); i++) {
                JSONObject r = history.getJSONObject(i);
                JSONObject sections = r.getJSONObject("sections");
                Release release = new Release(StrictJson.version(r, "version"),
                        LocalDate.parse(StrictJson.string(r, "publishedAt")).toString(),
                        r.isNull("headline") ? null : text(r.getJSONObject("headline")),
                        bullets(sections, "added"), bullets(sections, "fixed"), bullets(sections, "improved"));
                if (android(r)) releases.add(release);
            }
            releases.sort((a, b) -> compare(b.version, a.version));
            return new Feed(notices, releases);
        } catch (Exception e) {
            return null;
        }
    }

    private static boolean android(JSONObject value) throws JSONException, MalformedReleaseException {
        JSONArray platforms = value.getJSONArray("platforms");
        boolean matches = false;
        for (int i = 0; i < platforms.length(); i++) {
            Object p = platforms.get(i);
            if ("android".equals(p)) matches = true;
            else if (!"macos".equals(p) && !"windows".equals(p) && !"ios".equals(p)) {
                throw new MalformedReleaseException("platform");
            }
        }
        return matches;
    }

    private static LocalizedText text(JSONObject value) throws MalformedReleaseException {
        String zh = StrictJson.string(value, "zh");
        if (value.isNull("en")) return new LocalizedText(zh, "");
        if (!(value.opt("en") instanceof String en)) throw new MalformedReleaseException("en");
        return new LocalizedText(zh, en);
    }

    private static Action action(JSONObject n) throws JSONException, MalformedReleaseException {
        if (n.isNull("action")) return null;
        JSONObject action = n.getJSONObject("action");
        if (!(action.opt("url") instanceof String url)) return null;
        try {
            URI uri = URI.create(url);
            if (!"https".equalsIgnoreCase(uri.getScheme()) || uri.getHost() == null) return null;
        } catch (IllegalArgumentException e) {
            return null;
        }
        return new Action(text(action.getJSONObject("label")), url);
    }

    private static List<Bullet> bullets(JSONObject sections, String key) throws JSONException, MalformedReleaseException {
        List<Bullet> result = new ArrayList<>();
        if (sections.isNull(key)) return result;
        JSONArray items = sections.getJSONArray(key);
        for (int i = 0; i < items.length(); i++) {
            JSONObject item = items.getJSONObject(i);
            if (item.isNull("platforms") || android(item)) result.add(new Bullet(text(item)));
        }
        return result;
    }
}
