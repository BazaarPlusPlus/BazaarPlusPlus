package com.bazaarplusplus.android.release;

import com.bazaarplusplus.android.io.Sha256;

import org.tukaani.xz.XZInputStream;

import java.io.BufferedInputStream;
import java.io.FilterInputStream;
import java.io.IOException;
import java.io.InputStream;
import java.util.Collection;
import java.util.HashSet;
import java.util.Set;
import java.util.function.LongConsumer;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import java.util.zip.ZipEntry;
import java.util.zip.ZipInputStream;

/**
 * One Interop Package or Managed Payload inside an archive that every Game Adaptation shares. An archive entry is named
 * {@code <path in the package's zip>/<sha256 of its content>}, so adaptations share the files that do not differ.
 */
public final class CarriedPackage {
    private static final Pattern ENTRY = Pattern.compile("(.+)/([0-9a-f]{64})");

    public interface Sink {
        void file(String path, InputStream content) throws IOException;
    }

    /** Bytes of the compressed archive, the unit of the progress {@link #unpack} reports. */
    public final long size;
    private final Download.Source archive;
    private final Set<String> entries;

    public CarriedPackage(Download.Source archive, long size, Collection<String> entries) {
        this.archive = archive;
        this.size = size;
        this.entries = Set.copyOf(entries);
    }

    /** The caller must discard what the sink wrote when this throws. */
    public void unpack(Sink sink, LongConsumer read) throws IOException {
        Set<String> missing = new HashSet<>(entries);
        byte[] skipped = new byte[1 << 16];
        try (InputStream xz = new XZInputStream(new BufferedInputStream(Download.counting(archive, read).open(), 65536));
                ZipInputStream zip = new ZipInputStream(xz)) {
            ZipEntry entry;
            while (!missing.isEmpty() && (entry = zip.getNextEntry()) != null) {
                if (!missing.remove(entry.getName())) {
                    // ZipInputStream itself would skip in steps of 512 bytes.
                    while (zip.read(skipped) >= 0) {}
                    continue;
                }
                Matcher name = ENTRY.matcher(entry.getName());
                if (!name.matches()) throw new IOException("Invalid carried entry: " + entry.getName());
                Hashing content = new Hashing(zip);
                sink.file(name.group(1), content);
                if (!content.finish().equals(name.group(2))) throw new IOException("Corrupt carried file: " + name.group(1));
            }
        } catch (IllegalArgumentException e) {
            // ZipInputStream reports an undecodable entry name this way.
            throw new IOException("Corrupt carried archive", e);
        }
        if (!missing.isEmpty()) throw new IOException("The carried archive lacks " + missing.iterator().next());
    }

    private static final class Hashing extends FilterInputStream {
        private final Sha256 digest = new Sha256();

        Hashing(InputStream in) {
            super(in);
        }

        @Override
        public int read() throws IOException {
            byte[] one = new byte[1];
            return read(one, 0, 1) < 0 ? -1 : one[0] & 0xff;
        }

        @Override
        public int read(byte[] buffer, int offset, int length) throws IOException {
            int read = in.read(buffer, offset, length);
            if (read > 0) digest.update(buffer, offset, read);
            return read;
        }

        @Override
        public long skip(long count) {
            return 0;
        }

        @Override
        public void close() {}

        String finish() throws IOException {
            byte[] rest = new byte[8192];
            while (read(rest, 0, rest.length) >= 0) {}
            return digest.hex();
        }
    }
}
