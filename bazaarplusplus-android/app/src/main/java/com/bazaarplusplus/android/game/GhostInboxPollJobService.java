package com.bazaarplusplus.android.game;

import android.app.job.JobParameters;
import android.app.job.JobService;

import com.bazaarplusplus.android.diag.AppLog;

import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.atomic.AtomicBoolean;

/**
 * Native Android JobScheduler service that periodically polls {@code GET /ghost-battles/inbox/poll}
 * without Firebase/GMS and posts a local generic notification when new Ghost Battles arrive.
 */
public final class GhostInboxPollJobService extends JobService {
    static final String TAG = "BppGhostPollJob";
    static final int JOB_ID = 0x42505001;

    private final ExecutorService networkExecutor = Executors.newSingleThreadExecutor(r -> {
        Thread thread = new Thread(r, "bpp-ghost-poll-net");
        thread.setDaemon(true);
        return thread;
    });
    private volatile RunHandle currentRun;

    private static final class RunHandle {
        final AtomicBoolean stopped = new AtomicBoolean(false);
        final GhostPollEngine.UrlConnectionTransport transport = new GhostPollEngine.UrlConnectionTransport();
    }

    @Override
    public boolean onStartJob(JobParameters params) {
        if (!GhostPushBridge.shouldStartPollJob()) {
            return false;
        }
        RunHandle handle = new RunHandle();
        currentRun = handle;
        networkExecutor.execute(() -> {
            boolean reschedule = false;
            try {
                reschedule = GhostPushBridge.runScheduledPoll(
                        getApplicationContext(),
                        handle.transport,
                        handle.stopped);
            } catch (Throwable t) {
                AppLog.i(TAG, "ghost poll job failed: " + t.getClass().getSimpleName());
                reschedule = true;
            } finally {
                if (currentRun == handle) {
                    currentRun = null;
                }
                if (!handle.stopped.get()) {
                    jobFinished(params, reschedule);
                }
            }
        });
        return true;
    }

    @Override
    public boolean onStopJob(JobParameters params) {
        RunHandle handle = currentRun;
        currentRun = null;
        if (handle != null) {
            handle.stopped.set(true);
            handle.transport.cancel();
        }
        return true;
    }

    @Override
    public void onDestroy() {
        RunHandle handle = currentRun;
        currentRun = null;
        if (handle != null) {
            handle.stopped.set(true);
            handle.transport.cancel();
        }
        networkExecutor.shutdownNow();
        super.onDestroy();
    }
}
