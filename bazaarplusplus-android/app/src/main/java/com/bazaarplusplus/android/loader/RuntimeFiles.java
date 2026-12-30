package com.bazaarplusplus.android.loader;

import android.content.Context;
import android.content.res.AssetFileDescriptor;
import android.util.Log;

import com.bazaarplusplus.android.io.AtomicFiles;
import com.bazaarplusplus.android.release.CarriedPackage;
import com.bazaarplusplus.android.release.Download;
import com.bazaarplusplus.android.release.SafeNames;

import org.tukaani.xz.XZInputStream;

import java.io.BufferedInputStream;
import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.nio.file.FileAlreadyExistsException;
import java.nio.file.Files;
import java.nio.file.StandardCopyOption;
import java.util.Enumeration;
import java.util.function.LongConsumer;
import java.util.zip.CRC32;
import java.util.zip.CheckedInputStream;
import java.util.zip.ZipEntry;
import java.util.zip.ZipException;
import java.util.zip.ZipFile;
import java.util.zip.ZipInputStream;

/** Android 14 refuses to load a writable dex, so the bridge copy must be read-only. */
public final class RuntimeFiles {
    public static final String BRIDGE_ASSET = "bridge.dex";
    public static final String RUNTIME_ASSET = "lemon-runtime.zip.xz";
    public static final String RUNTIME_FACTS_ASSET = "bpp-runtime.json";

    // Early Apps kept the runtime zip itself in no_backup.
    private static final String LEGACY_RUNTIME_SUFFIX = "-lemon-runtime.zip";
    private static final String RUNTIME_PREFIX = "assets/LemonLoader/";
    private static final String LOADER_TREES = "loader";
    private static final String INTEROP_TREES = "interop-trees";
    private static final String INTEROP_PREFIX = RUNTIME_PREFIX + "runtime/interop/";

    private RuntimeFiles() {}

    public static boolean hasRuntime(Context context) {
        try (InputStream ignored = context.getAssets().open(RUNTIME_ASSET)) {
            return true;
        } catch (IOException e) {
            return false;
        }
    }

    public static RuntimeFacts facts(Context context) throws IOException {
        try (InputStream in = context.getAssets().open(RUNTIME_FACTS_ASSET)) {
            return RuntimeFacts.parse(new String(AtomicFiles.readAtMost(in, 1 << 16),
                    java.nio.charset.StandardCharsets.UTF_8));
        } catch (org.json.JSONException e) {
            throw new IOException("Unreadable " + RUNTIME_FACTS_ASSET, e);
        }
    }

    public static File bridgeDex(Context context, long appVersionCode) throws IOException {
        return extract(context, BRIDGE_ASSET, new File(context.getCodeCacheDir(), appVersionCode + "-" + BRIDGE_ASSET));
    }

    /** The archive bytes {@link #runtimeDir} will read, or 0 when the runtime is already unpacked. */
    public static long runtimeUnpackSize(Context context, String runtimeZipSha256) throws IOException {
        if (new File(new File(context.getNoBackupFilesDir(), LOADER_TREES), runtimeZipSha256).isDirectory()) return 0;
        try (AssetFileDescriptor fd = context.getAssets().openFd(RUNTIME_ASSET)) {
            return fd.getLength();
        }
    }

    public static File runtimeDir(Context context, String runtimeZipSha256, LongConsumer read) throws IOException {
        return runtimeDir(context.getNoBackupFilesDir(), runtimeZipSha256,
                Download.counting(() -> context.getAssets().open(RUNTIME_ASSET), read));
    }

    static File runtimeDir(File root, String sha256, Download.Source asset) throws IOException {
        File tree = install(new File(root, LOADER_TREES), sha256, tmp -> unpackRuntime(asset, tmp));
        File[] legacy = root.listFiles(file -> file.isFile() && file.getName().endsWith(LEGACY_RUNTIME_SUFFIX));
        if (legacy != null) for (File file : legacy) file.delete();
        return tree;
    }

    public static File interopDir(File noBackup, File zip, String sha256) throws IOException {
        return install(new File(noBackup, INTEROP_TREES), sha256, tmp -> unpackInterop(zip, tmp));
    }

    public static File interopDir(File noBackup, CarriedPackage carried, String sha256, LongConsumer read)
            throws IOException {
        return install(new File(noBackup, INTEROP_TREES), sha256,
                tmp -> carried.unpack((name, in) -> Files.copy(in, interopFile(tmp, name).toPath()), read));
    }

    public static boolean hasInterop(File noBackup, String sha256) {
        return new File(new File(noBackup, INTEROP_TREES), sha256).isDirectory();
    }

    private static File interopFile(File tree, String name) throws ZipException {
        String relative = name.startsWith(INTEROP_PREFIX) ? name.substring(INTEROP_PREFIX.length()) : "";
        if (!SafeNames.isFileName(relative)) throw new ZipException("The Interop Package holds " + name);
        return new File(tree, relative);
    }

    private interface Archive {
        void unpack(File tmp) throws IOException;
    }

    // Only a completed rename creates a digest directory. Keep the previous tree until the new one is ready.
    private static File install(File parent, String sha256, Archive archive) throws IOException {
        if (!sha256.matches("[0-9a-f]{64}")) throw new IOException("Invalid archive SHA-256");
        File target = new File(parent, sha256);
        if (!target.isDirectory()) {
            File tmp = new File(parent, sha256 + ".tmp");
            AtomicFiles.deleteTree(tmp);
            if (!tmp.mkdirs()) throw new IOException("Cannot create " + tmp);
            try {
                archive.unpack(tmp);
                Files.move(tmp.toPath(), target.toPath(), StandardCopyOption.ATOMIC_MOVE);
            } finally {
                if (tmp.exists()) AtomicFiles.deleteTree(tmp);
            }
        }
        File[] siblings = parent.listFiles();
        if (siblings != null) for (File sibling : siblings) {
            if (!sibling.equals(target)) AtomicFiles.deleteTree(sibling);
        }
        return target;
    }

    private static void unpackInterop(File zip, File tmp) throws IOException {
        // ZipFile also rejects a truncated archive whose last local entry is still readable.
        try (ZipFile archive = new ZipFile(zip)) {
            Enumeration<? extends ZipEntry> entries = archive.entries();
            if (!entries.hasMoreElements()) throw new ZipException("Empty Interop Package");
            while (entries.hasMoreElements()) {
                ZipEntry entry = entries.nextElement();
                String name = entry.getName();
                File file = interopFile(tmp, name);
                try (CheckedInputStream in = new CheckedInputStream(archive.getInputStream(entry), new CRC32())) {
                    long size = Files.copy(in, file.toPath());
                    if (size != entry.getSize() || in.getChecksum().getValue() != entry.getCrc()) {
                        throw new ZipException("Corrupt Interop Package entry: " + name);
                    }
                } catch (FileAlreadyExistsException e) {
                    throw new ZipException("Duplicate Interop Package entry: " + name);
                }
            }
        }
    }

    private static void unpackRuntime(Download.Source source, File tmp) throws IOException {
        try (InputStream xz = new XZInputStream(new BufferedInputStream(source.open(), 65536));
                ZipInputStream zip = new ZipInputStream(xz)) {
            ZipEntry entry = zip.getNextEntry();
            if (entry == null) throw new IOException("Empty archive");
            for (; entry != null; entry = zip.getNextEntry()) {
                String name = entry.getName();
                if (!name.startsWith(RUNTIME_PREFIX)) {
                    throw new IOException("Unexpected archive entry: " + name);
                }
                String relative = name.substring(RUNTIME_PREFIX.length());
                for (String part : relative.split("/", -1)) {
                    if (!SafeNames.isFileName(part)) throw new IOException("Invalid archive path: " + name);
                }
                File file = new File(tmp, relative);
                Files.createDirectories(file.toPath().getParent());
                Files.copy(zip, file.toPath());
            }
            // ZipInputStream stops before the end; xz only checks its integrity code and index there.
            byte[] rest = new byte[8192];
            while (xz.read(rest) >= 0) {}
        } catch (IllegalArgumentException e) {
            // ZipInputStream reports an undecodable entry name this way.
            throw new IOException("Corrupt runtime archive", e);
        }
        if (!new File(tmp, "payload.json").isFile()) throw new IOException("Missing runtime payload.json");
    }

    private static File extract(Context context, String asset, File target) throws IOException {
        long expected;
        try (AssetFileDescriptor fd = context.getAssets().openFd(asset)) {
            expected = fd.getLength();
        }
        if (target.isFile() && target.length() == expected && !target.canWrite()) return target;
        File parent = target.getParentFile();
        File[] siblings = parent == null ? null : parent.listFiles();
        if (siblings != null) {
            for (File sibling : siblings) {
                if (sibling.getName().endsWith("-" + asset) && !sibling.equals(target)) sibling.delete();
            }
        }
        File tmp = new File(target.getPath() + ".tmp");
        tmp.delete();
        long started = System.nanoTime();
        try (InputStream in = context.getAssets().open(asset); OutputStream out = new FileOutputStream(tmp)) {
            byte[] buffer = new byte[1 << 20];
            int read;
            while ((read = in.read(buffer)) > 0) out.write(buffer, 0, read);
        }
        target.setWritable(true);
        target.delete();
        if (!tmp.renameTo(target)) throw new IOException("Cannot move " + tmp + " to " + target);
        if (!target.setWritable(false, false)) throw new IOException("Cannot make " + target + " read-only");
        Log.i("BppGame", "extracted " + asset + " (" + target.length() + " bytes) in "
                + (System.nanoTime() - started) / 1_000_000 + " ms");
        return target;
    }
}
