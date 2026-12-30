package com.bazaarplusplus.android.launch;

import com.bazaarplusplus.android.release.CarriedPackage;
import com.bazaarplusplus.android.release.Download;
import com.bazaarplusplus.android.release.PlatformManifest;

import java.io.File;
import java.io.IOException;
import java.util.function.LongConsumer;

interface LaunchHost {
    boolean gamePrepared();

    Download.Source source(PlatformManifest.Artifact file);

    /** The file as the App carries it, or null when it must be downloaded. */
    default CarriedPackage carried(PlatformManifest.Artifact file) throws IOException {
        return null;
    }

    /** The archive bytes {@link #prepareGame} will unpack. */
    default long runtimeUnpackSize() throws IOException {
        return 0;
    }

    default Download.Source urlSource(String url, boolean identityEncoding) {
        return identityEncoding ? Download.httpIdentity(url) : Download.http(url);
    }

    long appVersionCode();

    LaunchRecord.App app();

    void prepareGame(File interopDir, LongConsumer runtimeRead) throws Exception;

    /** The Updater compares this PID with the Launch Record to reject records from earlier processes. */
    long processId();
}
