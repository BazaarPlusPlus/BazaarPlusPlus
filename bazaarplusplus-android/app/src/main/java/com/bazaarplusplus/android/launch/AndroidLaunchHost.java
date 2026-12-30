package com.bazaarplusplus.android.launch;

import android.content.Context;

import com.bazaarplusplus.android.BuildConfigFacts;
import com.bazaarplusplus.android.game.GameSession;
import com.bazaarplusplus.android.game.InstalledGame;
import com.bazaarplusplus.android.loader.RuntimeFacts;
import com.bazaarplusplus.android.loader.RuntimeFiles;
import com.bazaarplusplus.android.release.CarriedPackage;
import com.bazaarplusplus.android.release.CarriedRelease;
import com.bazaarplusplus.android.release.Download;
import com.bazaarplusplus.android.release.PlatformManifest;

import java.io.File;
import java.io.IOException;
import java.util.function.LongConsumer;

final class AndroidLaunchHost implements LaunchHost {
    private final Context context;
    private final InstalledGame game;
    private final RuntimeFacts runtime;

    AndroidLaunchHost(Context context, InstalledGame game, RuntimeFacts runtime) {
        this.context = context;
        this.game = game;
        this.runtime = runtime;
    }

    @Override
    public boolean gamePrepared() {
        return GameSession.isPrepared();
    }

    @Override
    public Download.Source source(PlatformManifest.Artifact file) {
        return Download.http(file.url);
    }

    @Override
    public CarriedPackage carried(PlatformManifest.Artifact file) throws IOException {
        return CarriedRelease.find(context.getAssets(), file);
    }

    @Override
    public long runtimeUnpackSize() throws IOException {
        return RuntimeFiles.runtimeUnpackSize(context, runtime.runtimeZipSha256);
    }

    @Override
    public Download.Source urlSource(String url, boolean identityEncoding) {
        return identityEncoding ? Download.httpIdentity(url) : Download.http(url);
    }

    @Override
    public long appVersionCode() {
        return BuildConfigFacts.versionCode(context);
    }

    @Override
    public LaunchRecord.App app() {
        return new LaunchRecord.App(context.getPackageName(), BuildConfigFacts.versionName(context),
                BuildConfigFacts.versionCode(context), runtime.nonManagedPayloadDigest);
    }

    @Override
    public void prepareGame(File interopDir, LongConsumer runtimeRead) throws Exception {
        long appVersionCode = BuildConfigFacts.versionCode(context);
        GameSession.prepare(context, game, new GameSession.Inputs(RuntimeFiles.bridgeDex(context, appVersionCode),
                RuntimeFiles.runtimeDir(context, runtime.runtimeZipSha256, runtimeRead), interopDir));
    }

    @Override
    public long processId() {
        return android.os.Process.myPid();
    }
}
