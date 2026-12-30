package com.bazaarplusplus.android.release;

import android.content.res.AssetFileDescriptor;
import android.content.res.AssetManager;

import com.bazaarplusplus.android.io.AtomicFiles;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

import java.io.IOException;
import java.io.InputStream;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Iterator;
import java.util.List;

public final class CarriedRelease {
    private static final String DIR = "bpp-release/";
    private static final int MAX_DOCUMENT = 1 << 20;

    /** The entries of one package and the archive that holds them. */
    static final class Contents {
        final String archive;
        final List<String> entries;

        Contents(String archive, List<String> entries) {
            this.archive = archive;
            this.entries = entries;
        }
    }

    private CarriedRelease() {}

    public static PlatformManifest manifest(AssetManager assets, ReleaseOrigin origin) {
        try {
            return PlatformManifest.decodeCarried(document(assets, "release.json"), origin);
        } catch (IOException | MalformedReleaseException e) {
            return null;
        }
    }

    /** Null when the App does not carry the file; the APK signature protects what it does carry. */
    public static CarriedPackage find(AssetManager assets, PlatformManifest.Artifact file) throws IOException {
        String index;
        try {
            index = document(assets, "packages.json");
        } catch (IOException e) {
            return null;
        }
        Contents contents = contents(index, file.sha256);
        if (contents == null) return null;
        String asset = DIR + contents.archive;
        try (AssetFileDescriptor fd = assets.openFd(asset)) {
            return new CarriedPackage(() -> assets.open(asset), fd.getLength(), contents.entries);
        }
    }

    static Contents contents(String index, String sha256) throws IOException {
        try {
            JSONObject json = new JSONObject(index);
            if (json.getInt("schemaVersion") != 1) throw new JSONException("Unknown packages.json schemaVersion");
            JSONObject archives = json.getJSONObject("archives");
            for (Iterator<String> names = archives.keys(); names.hasNext(); ) {
                String archive = names.next();
                JSONArray entries = archives.getJSONObject(archive).optJSONArray(sha256);
                if (entries == null) continue;
                List<String> list = new ArrayList<>();
                for (int i = 0; i < entries.length(); i++) list.add(entries.getString(i));
                return new Contents(archive, list);
            }
            return null;
        } catch (JSONException e) {
            throw new IOException("Unreadable carried packages.json", e);
        }
    }

    private static String document(AssetManager assets, String name) throws IOException {
        try (InputStream in = assets.open(DIR + name)) {
            return new String(AtomicFiles.readAtMost(in, MAX_DOCUMENT), StandardCharsets.UTF_8);
        }
    }
}
