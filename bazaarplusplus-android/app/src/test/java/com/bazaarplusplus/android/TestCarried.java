package com.bazaarplusplus.android;

import com.bazaarplusplus.android.io.Sha256;
import com.bazaarplusplus.android.release.CarriedPackage;

import org.tukaani.xz.LZMA2Options;
import org.tukaani.xz.XZOutputStream;

import java.io.ByteArrayInputStream;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.TreeMap;
import java.util.zip.CRC32;
import java.util.zip.ZipEntry;
import java.util.zip.ZipInputStream;
import java.util.zip.ZipOutputStream;

/** Packs package zips into one carried archive the way release/android/android-app.ts does. */
public final class TestCarried {
    private TestCarried() {}

    public static Map<String, byte[]> files(byte[] zip) throws IOException {
        Map<String, byte[]> files = new LinkedHashMap<>();
        try (ZipInputStream in = new ZipInputStream(new ByteArrayInputStream(zip))) {
            for (ZipEntry entry = in.getNextEntry(); entry != null; entry = in.getNextEntry()) {
                files.put(entry.getName(), in.readAllBytes());
            }
        }
        return files;
    }

    /** The first zip's package in an archive that also holds the others. */
    public static CarriedPackage pack(byte[] zip, byte[]... others) throws IOException {
        Map<String, byte[]> entries = new TreeMap<>();
        List<String> own = add(entries, zip);
        for (byte[] other : others) add(entries, other);
        byte[] archive = archive(entries);
        return new CarriedPackage(() -> new ByteArrayInputStream(archive), archive.length, own);
    }

    private static List<String> add(Map<String, byte[]> entries, byte[] zip) throws IOException {
        List<String> names = new ArrayList<>();
        for (Map.Entry<String, byte[]> file : files(zip).entrySet()) {
            String name = file.getKey() + "/" + Sha256.of(file.getValue());
            entries.put(name, file.getValue());
            names.add(name);
        }
        return names;
    }

    public static byte[] archive(Map<String, byte[]> entries) throws IOException {
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        try (ZipOutputStream zip = new ZipOutputStream(new XZOutputStream(out, new LZMA2Options()))) {
            zip.setMethod(ZipOutputStream.STORED);
            for (Map.Entry<String, byte[]> file : entries.entrySet()) {
                CRC32 crc = new CRC32();
                crc.update(file.getValue());
                ZipEntry entry = new ZipEntry(file.getKey());
                entry.setSize(file.getValue().length);
                entry.setCrc(crc.getValue());
                zip.putNextEntry(entry);
                zip.write(file.getValue());
            }
        }
        return out.toByteArray();
    }
}
