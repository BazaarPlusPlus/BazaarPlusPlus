package com.bazaarplusplus.android.release;

import com.bazaarplusplus.android.io.AtomicFiles;

import java.io.File;
import java.io.IOException;

public final class AnnouncementCache {
    private AnnouncementCache() {}

    public static Announcements.Feed load(ReleaseOrigin origin, File cache) {
        return load(Download.http(origin.announcementsUrl(), 5000, false), cache);
    }

    static Announcements.Feed load(Download.Source source, File cache) {
        try {
            String json = Download.text(source, 2 * 1024 * 1024);
            Announcements.Feed feed = Announcements.parse(json);
            if (feed != null) {
                try {
                    AtomicFiles.writeUtf8(cache, json);
                } catch (IOException ignored) {
                    // A full cache should not hide a valid response.
                }
                return feed;
            }
        } catch (IOException | RuntimeException ignored) {
            // Offline. Apply the same schema and expiry checks to the cache.
        }
        return Announcements.parse(AtomicFiles.readUtf8(cache));
    }
}
