package com.bazaarplusplus.android.game;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertNotNull;
import static org.junit.Assert.assertNull;
import static org.junit.Assert.assertTrue;

import org.junit.Rule;
import org.junit.Test;
import org.junit.rules.TemporaryFolder;

import java.io.File;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.security.KeyStoreException;
import java.security.SecureRandom;
import java.security.UnrecoverableKeyException;
import java.util.Collections;

import javax.crypto.AEADBadTagException;
import javax.crypto.Cipher;
import javax.crypto.KeyGenerator;
import javax.crypto.SecretKey;
import javax.crypto.spec.GCMParameterSpec;

public final class GhostPushStoreTest {
    @Rule
    public final TemporaryFolder tmp = new TemporaryFolder();

    static final class TestSecretBox implements GhostPushStore.SecretBox {
        private final SecretKey key;
        private final SecureRandom rng = new SecureRandom();
        private byte[] lastIv;
        boolean throwTransientIo;
        boolean throwPermanentMissingKey;

        TestSecretBox() {
            try {
                KeyGenerator gen = KeyGenerator.getInstance("AES");
                gen.init(256);
                this.key = gen.generateKey();
            } catch (Exception e) {
                throw new AssertionError(e);
            }
        }

        @Override
        public byte[] encrypt(byte[] plaintext) throws Exception {
            if (throwTransientIo) throw new IOException("simulated transient keystore io");
            byte[] iv = new byte[12];
            rng.nextBytes(iv);
            lastIv = iv;
            Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
            cipher.init(Cipher.ENCRYPT_MODE, key, new GCMParameterSpec(128, iv));
            cipher.updateAAD("bpp-ghost-push-state-v1".getBytes(StandardCharsets.UTF_8));
            return cipher.doFinal(plaintext);
        }

        @Override
        public byte[] decrypt(byte[] iv, byte[] ciphertext) throws Exception {
            if (throwTransientIo) throw new IOException("simulated transient keystore io");
            if (throwPermanentMissingKey) {
                throw new UnrecoverableKeyException("Ghost push encryption key missing");
            }
            Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
            cipher.init(Cipher.DECRYPT_MODE, key, new GCMParameterSpec(128, iv));
            cipher.updateAAD("bpp-ghost-push-state-v1".getBytes(StandardCharsets.UTF_8));
            return cipher.doFinal(ciphertext);
        }

        @Override
        public byte[] lastIv() {
            return lastIv;
        }
    }

    @Test
    public void installationIdPersistsStablyAndEncryptedCredentialsNeverLeakPlaintext() throws Exception {
        File dir = tmp.newFolder("ghost-push");
        TestSecretBox box = new TestSecretBox();
        GhostPushStore store = new GhostPushStore(dir, box);

        String id1 = store.getOrCreateInstallationId();
        String id2 = store.getOrCreateInstallationId();
        assertNotNull(id1);
        assertEquals(id1, id2);
        assertTrue(GhostPollEngine.isValidInstallationId(id1));

        String token = "bppp1.ZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZ";
        String secret = GhostPollEngine.generateRevokeSecret();
        String cursor = "p1.42.YYYYYYYYYYYYYYYYYYYYYYYYYYYYYYYYYYYYYYYYYYY";
        String gen = "gen0123456789abcdef012";
        GhostPushStore.RevokeItem pending = new GhostPushStore.RevokeItem(
                id1, "old0123456789abcdef012", GhostPollEngine.generateRevokeSecret());

        GhostPushStore.StoredState saved = new GhostPushStore.StoredState(
                GhostPushStore.STATUS_ACTIVE,
                "900001",
                id1,
                gen,
                2,
                1_900_000_000_000L,
                900,
                token,
                secret,
                cursor,
                1_000L,
                "2026-12-31",
                1,
                5L,
                false,
                Collections.singletonList(pending));
        assertTrue(store.saveState(saved));

        File encFile = new File(dir, "credentials.enc");
        String rawOnDisk = new String(Files.readAllBytes(encFile.toPath()), StandardCharsets.UTF_8);
        assertFalse(rawOnDisk.contains(token));
        assertFalse(rawOnDisk.contains(secret));
        assertFalse(rawOnDisk.contains("900001"));

        GhostPushStore.LoadOutcome loaded = store.loadState();
        assertFalse(loaded.permanentCorruption);
        assertFalse(loaded.transientError);
        assertEquals(GhostPushStore.STATUS_ACTIVE, loaded.state.status);
        assertEquals("900001", loaded.state.accountId);
        assertEquals(token, loaded.state.pollToken);
        assertEquals(1, loaded.state.pendingRevokes.size());
        assertEquals("old0123456789abcdef012", loaded.state.pendingRevokes.get(0).generation);

        // Completely empty state deletes credentials.enc cleanly.
        assertTrue(store.saveState(GhostPushStore.StoredState.empty(6L)));
        assertFalse(encFile.exists());
    }

    @Test
    public void distinguishesTransientIoFromPermanentKeyLoss() throws Exception {
        File dir = tmp.newFolder("ghost-push-err");
        TestSecretBox box = new TestSecretBox();
        GhostPushStore store = new GhostPushStore(dir, box);

        GhostPushStore.StoredState saved = new GhostPushStore.StoredState(
                GhostPushStore.STATUS_ACTIVE,
                "900002",
                store.getOrCreateInstallationId(),
                "gen0123456789abcdef012",
                1,
                1_900_000_000_000L,
                900,
                "bppp1.XXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXX",
                GhostPollEngine.generateRevokeSecret(),
                "p1.0.XXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXX",
                0L,
                "",
                0,
                1L,
                false,
                Collections.emptyList());
        assertTrue(store.saveState(saved));

        // Transient IO error must NOT quarantine credentials.enc.
        box.throwTransientIo = true;
        GhostPushStore.LoadOutcome transientLoad = store.loadState();
        assertTrue(transientLoad.transientError);
        assertFalse(transientLoad.permanentCorruption);
        assertTrue(new File(dir, "credentials.enc").exists());

        // Recovery works once transient IO clears.
        box.throwTransientIo = false;
        assertEquals("900002", store.loadState().state.accountId);

        // Permanent missing key quarantines credentials.enc.
        box.throwPermanentMissingKey = true;
        GhostPushStore.LoadOutcome perm = store.loadState();
        assertTrue(perm.permanentCorruption);
        assertFalse(new File(dir, "credentials.enc").exists());

        assertTrue(GhostPushStore.isPermanentKeyFailure(
                new KeyStoreException("wrapper", new AEADBadTagException("bad tag"))));
        assertFalse(GhostPushStore.isPermanentKeyFailure(
                new KeyStoreException("wrapper", new IOException("disk busy"))));
    }

    @Test
    public void tapRecordRoundTripsAtomically() throws Exception {
        GhostPushStore store = new GhostPushStore(tmp.newFolder("tap-test"), new TestSecretBox());
        assertNull(store.loadTap());
        GhostPushStore.TapRecord tap = new GhostPushStore.TapRecord(
                "tap_01", "loc0123456789abcdef012", "900001", "gen0123456789abcdef012",
                50_000L, 10_000L, 12_000L, true, true);
        assertTrue(store.saveTap(tap));
        GhostPushStore.TapRecord loaded = store.loadTap();
        assertNotNull(loaded);
        assertEquals("tap_01", loaded.tapId);
        assertTrue(loaded.tapped);
        assertTrue(loaded.autoLaunchPending);
        assertTrue(store.deleteTap());
        assertNull(store.loadTap());
    }
}
