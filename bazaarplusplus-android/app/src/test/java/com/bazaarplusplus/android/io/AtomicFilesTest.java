package com.bazaarplusplus.android.io;

import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertTrue;

import org.junit.Rule;
import org.junit.Test;
import org.junit.rules.TemporaryFolder;

import java.io.File;
import java.io.IOException;
import java.nio.file.Files;

public class AtomicFilesTest {
    @Rule public TemporaryFolder tmp = new TemporaryFolder();

    @Test
    public void deleteTreeUnlinksDirectoriesWithoutDeletingTheirContents() throws IOException {
        File target = tmp.newFolder("installed");
        File assembly = new File(target, "Assembly-CSharp.dll");
        assertTrue(assembly.createNewFile());
        File stale = tmp.newFolder("stale");
        File link = new File(stale, "assemblies");
        Files.createSymbolicLink(link.toPath(), target.toPath());

        AtomicFiles.deleteTree(stale);

        assertFalse(stale.exists());
        assertFalse(Files.isSymbolicLink(link.toPath()));
        assertTrue(assembly.isFile());
    }
}
