package com.bazaarplusplus.android.game;

import android.content.Context;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyPermanentlyInvalidatedException;
import android.security.keystore.KeyProperties;
import android.security.keystore.UserNotAuthenticatedException;

import com.bazaarplusplus.android.io.AtomicFiles;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.StandardCopyOption;
import java.security.GeneralSecurityException;
import java.security.KeyStore;
import java.security.KeyStoreException;
import java.security.ProviderException;
import java.security.UnrecoverableKeyException;
import java.util.ArrayList;
import java.util.Base64;
import java.util.Collections;
import java.util.List;
import java.util.Locale;
import java.util.Objects;

import javax.crypto.AEADBadTagException;
import javax.crypto.Cipher;
import javax.crypto.KeyGenerator;
import javax.crypto.SecretKey;
import javax.crypto.spec.GCMParameterSpec;

/**
 * Encrypted local store for Android background Ghost Battle poll credentials, pending revokes,
 * installation identity, and one-time notification tap handoff under {@code noBackupFilesDir/ghost-push/}.
 */
class GhostPushStore {
    static final String STATUS_NONE = "none";
    static final String STATUS_ACTIVE = "active";
    static final String STATUS_INVALIDATED = "invalidated";
    static final String STATUS_CORRUPT = "corrupt";
    static final String STATUS_TEMPORARILY_UNAVAILABLE = "temporarily_unavailable";
    static final int MAX_PENDING_REVOKES = 8;

    private static final String KEY_ALIAS = "bpp_ghost_push_aes_v1";
    private static final String KEYSTORE_PROVIDER = "AndroidKeyStore";
    private static final String TRANSFORMATION = "AES/GCM/NoPadding";
    private static final int GCM_IV_BYTES = 12;
    private static final int GCM_TAG_BITS = 128;
    private static final int MAX_FILE_BYTES = 64 * 1024;
    private static final int ENVELOPE_VERSION = 1;
    private static final byte[] AAD = "bpp-ghost-push-state-v1".getBytes(StandardCharsets.UTF_8);

    interface SecretBox {
        byte[] encrypt(byte[] plaintext) throws Exception;

        byte[] decrypt(byte[] iv, byte[] ciphertext) throws Exception;

        byte[] lastIv();
    }

    static final class AndroidKeystoreSecretBox implements SecretBox {
        private byte[] lastIv;

        private SecretKey getOrCreateKey() throws GeneralSecurityException, IOException {
            KeyStore ks = KeyStore.getInstance(KEYSTORE_PROVIDER);
            ks.load(null);
            if (ks.containsAlias(KEY_ALIAS)) {
                KeyStore.Entry entry = ks.getEntry(KEY_ALIAS, null);
                if (entry instanceof KeyStore.SecretKeyEntry) {
                    return ((KeyStore.SecretKeyEntry) entry).getSecretKey();
                }
            }
            KeyGenerator generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, KEYSTORE_PROVIDER);
            KeyGenParameterSpec spec = new KeyGenParameterSpec.Builder(
                    KEY_ALIAS,
                    KeyProperties.PURPOSE_ENCRYPT | KeyProperties.PURPOSE_DECRYPT)
                    .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                    .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                    .setKeySize(256)
                    .setUserAuthenticationRequired(false)
                    .setRandomizedEncryptionRequired(true)
                    .build();
            generator.init(spec);
            return generator.generateKey();
        }

        private SecretKey getExistingKey() throws GeneralSecurityException, IOException {
            KeyStore ks = KeyStore.getInstance(KEYSTORE_PROVIDER);
            ks.load(null);
            if (!ks.containsAlias(KEY_ALIAS)) {
                return null;
            }
            KeyStore.Entry entry = ks.getEntry(KEY_ALIAS, null);
            if (entry instanceof KeyStore.SecretKeyEntry) {
                return ((KeyStore.SecretKeyEntry) entry).getSecretKey();
            }
            return null;
        }

        @Override
        public byte[] encrypt(byte[] plaintext) throws Exception {
            SecretKey key = getOrCreateKey();
            Cipher cipher = Cipher.getInstance(TRANSFORMATION);
            cipher.init(Cipher.ENCRYPT_MODE, key);
            lastIv = cipher.getIV();
            cipher.updateAAD(AAD);
            return cipher.doFinal(plaintext);
        }

        @Override
        public byte[] decrypt(byte[] iv, byte[] ciphertext) throws Exception {
            SecretKey key = getExistingKey();
            if (key == null) {
                throw new UnrecoverableKeyException("Ghost push encryption key missing");
            }
            Cipher cipher = Cipher.getInstance(TRANSFORMATION);
            cipher.init(Cipher.DECRYPT_MODE, key, new GCMParameterSpec(GCM_TAG_BITS, iv));
            cipher.updateAAD(AAD);
            return cipher.doFinal(ciphertext);
        }

        @Override
        public byte[] lastIv() {
            return lastIv;
        }
    }

    static final class RevokeItem {
        final String installationId;
        final String generation;
        final String revokeSecret;

        RevokeItem(String installationId, String generation, String revokeSecret) {
            this.installationId = installationId;
            this.generation = (generation == null || generation.isEmpty()) ? null : generation;
            this.revokeSecret = revokeSecret;
        }

        boolean sameTarget(RevokeItem other) {
            return other != null
                    && installationId.equals(other.installationId)
                    && revokeSecret.equals(other.revokeSecret);
        }

        JSONObject toJson() throws JSONException {
            JSONObject obj = new JSONObject();
            obj.put("installation_id", installationId);
            if (generation != null) {
                obj.put("generation", generation);
            }
            obj.put("revoke_secret", revokeSecret);
            return obj;
        }

        static RevokeItem fromJson(JSONObject obj) {
            if (obj == null) return null;
            String inst = optNonEmpty(obj, "installation_id");
            String gen = optNonEmpty(obj, "generation");
            String secret = optNonEmpty(obj, "revoke_secret");
            if (!GhostPollEngine.isValidInstallationId(inst)
                    || (gen != null && !GhostPollEngine.isValidLocator(gen))
                    || secret == null
                    || secret.length() < 32
                    || secret.length() > 128) {
                return null;
            }
            return new RevokeItem(inst, gen, secret);
        }
    }

    static final class StoredState {
        final String status;
        final String accountId;
        final String installationId;
        final String generation;
        final int registrationVersion;
        final long expiresAtMs;
        final int pollIntervalSeconds;
        final String pollToken;
        final String revokeSecret;
        final String cursor;
        final String quotaAccountId;
        final long lastNotifiedAtMs;
        final String quotaUtcDay;
        final int quotaCount;
        final long localRevision;
        final boolean cursorInvalid;
        final List<RevokeItem> pendingRevokes;
        final RevokeItem stagedRegisterRevoke;

        StoredState(
                String status,
                String accountId,
                String installationId,
                String generation,
                int registrationVersion,
                long expiresAtMs,
                int pollIntervalSeconds,
                String pollToken,
                String revokeSecret,
                String cursor,
                long lastNotifiedAtMs,
                String quotaUtcDay,
                int quotaCount,
                long localRevision,
                boolean cursorInvalid,
                List<RevokeItem> pendingRevokes) {
            this(
                    status,
                    accountId,
                    installationId,
                    generation,
                    registrationVersion,
                    expiresAtMs,
                    pollIntervalSeconds,
                    pollToken,
                    revokeSecret,
                    cursor,
                    accountId,
                    lastNotifiedAtMs,
                    quotaUtcDay,
                    quotaCount,
                    localRevision,
                    cursorInvalid,
                    pendingRevokes,
                    null);
        }

        StoredState(
                String status,
                String accountId,
                String installationId,
                String generation,
                int registrationVersion,
                long expiresAtMs,
                int pollIntervalSeconds,
                String pollToken,
                String revokeSecret,
                String cursor,
                String quotaAccountId,
                long lastNotifiedAtMs,
                String quotaUtcDay,
                int quotaCount,
                long localRevision,
                boolean cursorInvalid,
                List<RevokeItem> pendingRevokes,
                RevokeItem stagedRegisterRevoke) {
            this.status = status;
            this.accountId = accountId;
            this.installationId = installationId;
            this.generation = generation;
            this.registrationVersion = registrationVersion;
            this.expiresAtMs = expiresAtMs;
            this.pollIntervalSeconds = pollIntervalSeconds;
            this.pollToken = pollToken;
            this.revokeSecret = revokeSecret;
            this.cursor = cursor;
            this.quotaAccountId = quotaAccountId;
            this.lastNotifiedAtMs = lastNotifiedAtMs;
            this.quotaUtcDay = quotaUtcDay;
            this.quotaCount = quotaCount;
            this.localRevision = localRevision;
            this.cursorInvalid = cursorInvalid;
            this.pendingRevokes = pendingRevokes == null || pendingRevokes.isEmpty()
                    ? Collections.emptyList()
                    : Collections.unmodifiableList(new ArrayList<>(pendingRevokes));
            this.stagedRegisterRevoke = stagedRegisterRevoke;
        }

        static StoredState empty(long revision) {
            return new StoredState(STATUS_NONE, null, null, null, 0, 0L, 900,
                    null, null, null, null, 0L, "", 0, revision, false, Collections.emptyList(), null);
        }

        static StoredState errorState(String status, long revision) {
            return new StoredState(status, null, null, null, 0, 0L, 900,
                    null, null, null, null, 0L, "", 0, revision, false, Collections.emptyList(), null);
        }

        boolean hasActiveRevokeMaterial() {
            return GhostPollEngine.isValidInstallationId(installationId)
                    && GhostPollEngine.isValidLocator(generation)
                    && revokeSecret != null && revokeSecret.length() >= 32;
        }

        boolean isCompletelyEmpty() {
            return STATUS_NONE.equals(status)
                    && pendingRevokes.isEmpty()
                    && stagedRegisterRevoke == null
                    && quotaCount == 0
                    && lastNotifiedAtMs <= 0L;
        }

        boolean canPoll() {
            return STATUS_ACTIVE.equals(status)
                    && !cursorInvalid
                    && accountId != null && !accountId.isEmpty()
                    && pollToken != null && !pollToken.isEmpty()
                    && cursor != null && !cursor.isEmpty();
        }

        StoredState withStagedRegister(RevokeItem staged, long nextRevision) {
            return new StoredState(status, accountId, installationId, generation, registrationVersion,
                    expiresAtMs, pollIntervalSeconds, pollToken, revokeSecret, cursor, quotaAccountId,
                    lastNotifiedAtMs, quotaUtcDay, quotaCount, nextRevision, cursorInvalid,
                    pendingRevokes, staged);
        }

        StoredState withCursorAndQuota(
                String nextCursor,
                long nextLastNotifiedAtMs,
                String nextQuotaDay,
                int nextQuotaCount,
                long nextRevision) {
            String effectiveQuotaAccount = accountId != null ? accountId : quotaAccountId;
            return new StoredState(status, accountId, installationId, generation, registrationVersion,
                    expiresAtMs, pollIntervalSeconds, pollToken, revokeSecret, nextCursor,
                    effectiveQuotaAccount, nextLastNotifiedAtMs, nextQuotaDay, nextQuotaCount,
                    nextRevision, false, pendingRevokes, stagedRegisterRevoke);
        }

        StoredState withCursorInvalid(long nextRevision) {
            return new StoredState(status, accountId, installationId, generation, registrationVersion,
                    expiresAtMs, pollIntervalSeconds, pollToken, revokeSecret, cursor, quotaAccountId,
                    lastNotifiedAtMs, quotaUtcDay, quotaCount, nextRevision, true,
                    pendingRevokes, stagedRegisterRevoke);
        }

        StoredState withInvalidated(long nextRevision) {
            List<RevokeItem> queue = stagedRegisterRevoke != null
                    ? appendBoundedRevoke(pendingRevokes, stagedRegisterRevoke)
                    : pendingRevokes;
            return new StoredState(STATUS_INVALIDATED, accountId, installationId, generation,
                    registrationVersion, expiresAtMs, pollIntervalSeconds, null, null, cursor,
                    quotaAccountId, lastNotifiedAtMs, quotaUtcDay, quotaCount, nextRevision, false,
                    queue, null);
        }

        StoredState withPromotedStagedRevoke(long nextRevision) {
            if (stagedRegisterRevoke == null) {
                return this;
            }
            return new StoredState(status, accountId, installationId, generation,
                    registrationVersion, expiresAtMs, pollIntervalSeconds, pollToken, revokeSecret,
                    cursor, quotaAccountId, lastNotifiedAtMs, quotaUtcDay, quotaCount, nextRevision,
                    cursorInvalid, appendBoundedRevoke(pendingRevokes, stagedRegisterRevoke), null);
        }

        StoredState withDeactivatedToRevokeQueue(long nextRevision) {
            List<RevokeItem> queue = pendingRevokes;
            if (hasActiveRevokeMaterial()) {
                queue = appendBoundedRevoke(
                        queue, new RevokeItem(installationId, generation, revokeSecret));
            }
            if (stagedRegisterRevoke != null) {
                queue = appendBoundedRevoke(queue, stagedRegisterRevoke);
            }
            String effectiveQuotaAccount = accountId != null ? accountId : quotaAccountId;
            return new StoredState(STATUS_NONE, null, installationId, null, 0, 0L, 900,
                    null, null, null, effectiveQuotaAccount, lastNotifiedAtMs, quotaUtcDay, quotaCount,
                    nextRevision, false, queue, null);
        }

        StoredState withAddedPendingRevoke(RevokeItem item, long nextRevision) {
            return new StoredState(status, accountId, installationId, generation, registrationVersion,
                    expiresAtMs, pollIntervalSeconds, pollToken, revokeSecret, cursor, quotaAccountId,
                    lastNotifiedAtMs, quotaUtcDay, quotaCount, nextRevision, cursorInvalid,
                    appendBoundedRevoke(pendingRevokes, item), stagedRegisterRevoke);
        }

        StoredState withoutPendingRevoke(RevokeItem item, long nextRevision) {
            if (pendingRevokes.isEmpty() || item == null) {
                return this;
            }
            List<RevokeItem> remaining = new ArrayList<>(pendingRevokes.size());
            for (RevokeItem candidate : pendingRevokes) {
                if (!candidate.sameTarget(item)) {
                    remaining.add(candidate);
                }
            }
            return new StoredState(status, accountId, installationId, generation, registrationVersion,
                    expiresAtMs, pollIntervalSeconds, pollToken, revokeSecret, cursor, quotaAccountId,
                    lastNotifiedAtMs, quotaUtcDay, quotaCount, nextRevision, cursorInvalid,
                    remaining, stagedRegisterRevoke);
        }

        private static List<RevokeItem> appendBoundedRevoke(List<RevokeItem> base, RevokeItem item) {
            if (item == null) return base;
            String preservedGeneration = item.generation;
            List<RevokeItem> next = new ArrayList<>(base.size() + 1);
            for (RevokeItem existing : base) {
                if (!existing.sameTarget(item)) {
                    next.add(existing);
                } else if (preservedGeneration == null && existing.generation != null) {
                    preservedGeneration = existing.generation;
                }
            }
            next.add(preservedGeneration != null && item.generation == null
                    ? new RevokeItem(item.installationId, preservedGeneration, item.revokeSecret)
                    : item);
            if (next.size() > MAX_PENDING_REVOKES) {
                next = new ArrayList<>(next.subList(next.size() - MAX_PENDING_REVOKES, next.size()));
            }
            return next;
        }

        JSONObject toStorageJson() throws JSONException {
            JSONObject obj = new JSONObject();
            obj.put("status", status);
            if (accountId != null) obj.put("account_id", accountId);
            if (installationId != null) obj.put("installation_id", installationId);
            if (generation != null) obj.put("generation", generation);
            obj.put("registration_version", registrationVersion);
            obj.put("expires_at_ms", expiresAtMs);
            obj.put("poll_interval_seconds", pollIntervalSeconds);
            if (pollToken != null) obj.put("poll_token", pollToken);
            if (revokeSecret != null) obj.put("revoke_secret", revokeSecret);
            if (cursor != null) obj.put("cursor", cursor);
            if (quotaAccountId != null) obj.put("quota_account_id", quotaAccountId);
            obj.put("last_notified_at_ms", lastNotifiedAtMs);
            obj.put("quota_utc_day", quotaUtcDay == null ? "" : quotaUtcDay);
            obj.put("quota_count", quotaCount);
            obj.put("local_revision", localRevision);
            obj.put("cursor_invalid", cursorInvalid);
            if (!pendingRevokes.isEmpty()) {
                JSONArray arr = new JSONArray();
                for (RevokeItem item : pendingRevokes) {
                    arr.put(item.toJson());
                }
                obj.put("pending_revokes", arr);
            }
            if (stagedRegisterRevoke != null) {
                obj.put("staged_register_revoke", stagedRegisterRevoke.toJson());
            }
            return obj;
        }

        static StoredState fromStorageJson(JSONObject obj) {
            String status = optNonEmpty(obj, "status");
            if (status == null) status = STATUS_NONE;
            List<RevokeItem> revokes = new ArrayList<>();
            JSONArray arr = obj.optJSONArray("pending_revokes");
            if (arr != null) {
                for (int i = 0; i < arr.length() && revokes.size() < MAX_PENDING_REVOKES; i++) {
                    RevokeItem item = RevokeItem.fromJson(arr.optJSONObject(i));
                    if (item != null) {
                        revokes.add(item);
                    }
                }
            }
            if ("pending_revoke".equals(status)) {
                RevokeItem legacy = RevokeItem.fromJson(obj);
                if (legacy != null) {
                    revokes = appendBoundedRevoke(revokes, legacy);
                }
                status = STATUS_NONE;
            }
            String accountId = optNonEmpty(obj, "account_id");
            String quotaAccountId = optNonEmpty(obj, "quota_account_id");
            if (quotaAccountId == null) {
                quotaAccountId = accountId;
            }
            RevokeItem staged = RevokeItem.fromJson(obj.optJSONObject("staged_register_revoke"));
            return new StoredState(
                    status,
                    accountId,
                    optNonEmpty(obj, "installation_id"),
                    optNonEmpty(obj, "generation"),
                    obj.optInt("registration_version", 0),
                    obj.optLong("expires_at_ms", 0L),
                    obj.optInt("poll_interval_seconds", 900),
                    optNonEmpty(obj, "poll_token"),
                    optNonEmpty(obj, "revoke_secret"),
                    optNonEmpty(obj, "cursor"),
                    quotaAccountId,
                    obj.optLong("last_notified_at_ms", 0L),
                    obj.optString("quota_utc_day", ""),
                    obj.optInt("quota_count", 0),
                    obj.optLong("local_revision", 1L),
                    obj.optBoolean("cursor_invalid", false),
                    revokes,
                    staged);
        }
    }

    static final class TapRecord {
        final String tapId;
        final String locator;
        final String accountId;
        final String generation;
        final long expiresAtMs;
        final long issuedAtMs;
        final long tappedAtMs;
        final boolean tapped;
        final boolean autoLaunchPending;

        TapRecord(
                String tapId,
                String locator,
                String accountId,
                String generation,
                long expiresAtMs,
                long issuedAtMs,
                long tappedAtMs,
                boolean tapped,
                boolean autoLaunchPending) {
            this.tapId = tapId;
            this.locator = locator;
            this.accountId = accountId;
            this.generation = generation;
            this.expiresAtMs = expiresAtMs;
            this.issuedAtMs = issuedAtMs;
            this.tappedAtMs = tappedAtMs;
            this.tapped = tapped;
            this.autoLaunchPending = autoLaunchPending;
        }

        TapRecord markTapped(long nowMs, boolean autoLaunchPending) {
            return new TapRecord(tapId, locator, accountId, generation, expiresAtMs,
                    issuedAtMs, nowMs, true, autoLaunchPending);
        }

        TapRecord consumeAutoLaunch() {
            return new TapRecord(tapId, locator, accountId, generation, expiresAtMs,
                    issuedAtMs, tappedAtMs, tapped, false);
        }

        JSONObject toStorageJson() throws JSONException {
            JSONObject obj = new JSONObject();
            obj.put("tap_id", tapId);
            obj.put("id", locator);
            if (accountId != null) obj.put("account_id", accountId);
            if (generation != null) obj.put("generation", generation);
            obj.put("expires_at_ms", expiresAtMs);
            obj.put("issued_at_ms", issuedAtMs);
            obj.put("tapped_at_ms", tappedAtMs);
            obj.put("tapped", tapped);
            obj.put("auto_launch_pending", autoLaunchPending);
            return obj;
        }

        JSONObject toPeekJson() throws JSONException {
            JSONObject obj = new JSONObject();
            obj.put("tap_id", tapId);
            obj.put("id", locator);
            if (accountId != null) obj.put("account_id", accountId);
            obj.put("expires_at_ms", expiresAtMs);
            obj.put("tapped_at_ms", tappedAtMs);
            return obj;
        }

        static TapRecord fromStorageJson(JSONObject obj) {
            String tapId = optNonEmpty(obj, "tap_id");
            String locator = optNonEmpty(obj, "id");
            if (tapId == null || locator == null || !GhostPollEngine.isValidLocator(locator)) {
                return null;
            }
            return new TapRecord(
                    tapId,
                    locator,
                    optNonEmpty(obj, "account_id"),
                    optNonEmpty(obj, "generation"),
                    obj.optLong("expires_at_ms", 0L),
                    obj.optLong("issued_at_ms", 0L),
                    obj.optLong("tapped_at_ms", 0L),
                    obj.optBoolean("tapped", false),
                    obj.optBoolean("auto_launch_pending", false));
        }
    }

    static final class LoadOutcome {
        final StoredState state;
        final boolean permanentCorruption;
        final boolean transientError;

        LoadOutcome(StoredState state, boolean permanentCorruption, boolean transientError) {
            this.state = state;
            this.permanentCorruption = permanentCorruption;
            this.transientError = transientError;
        }
    }

    private final File dir;
    private final File installationIdFile;
    private final File credentialsFile;
    private final File tapFile;
    private final File disablePendingFile;
    private final SecretBox box;

    GhostPushStore(Context appContext) {
        this(new File(appContext.getNoBackupFilesDir(), "ghost-push"), new AndroidKeystoreSecretBox());
    }

    GhostPushStore(File dir, SecretBox box) {
        this.dir = dir;
        this.installationIdFile = new File(dir, "installation.id");
        this.credentialsFile = new File(dir, "credentials.enc");
        this.tapFile = new File(dir, "tap.json");
        this.disablePendingFile = new File(dir, "disable.pending");
        this.box = box;
    }

    boolean markDisablePending() {
        if (disablePendingFile.isFile()) {
            return true;
        }
        try {
            writeAtomicUtf8(disablePendingFile, "1");
            return true;
        } catch (IOException e) {
            return false;
        }
    }

    void clearDisablePending() {
        if (disablePendingFile.exists()) {
            //noinspection ResultOfMethodCallIgnored
            disablePendingFile.delete();
        }
    }

    boolean isDisablePending() {
        return disablePendingFile.isFile();
    }

    /**
     * Persists a stable installation ID before the very first registration POST so even an abrupt
     * process kill mid-request reuses the exact same installation_id on retry.
     */
    String getOrCreateInstallationId() {
        if (installationIdFile.exists()) {
            try (FileInputStream in = new FileInputStream(installationIdFile)) {
                String existing = new String(AtomicFiles.readAtMost(in, 256), StandardCharsets.UTF_8).trim();
                if (GhostPollEngine.isValidInstallationId(existing)) {
                    return existing;
                }
            } catch (IOException e) {
                // Never overwrite an existing installation.id on transient filesystem read error.
                return null;
            }
        }
        String fresh = GhostPollEngine.generateInstallationId();
        try {
            writeAtomicUtf8(installationIdFile, fresh);
            return fresh;
        } catch (IOException e) {
            return null;
        }
    }

    LoadOutcome loadState() {
        if (!credentialsFile.isFile()) {
            return new LoadOutcome(StoredState.empty(0L), false, false);
        }
        String raw;
        try (FileInputStream in = new FileInputStream(credentialsFile)) {
            byte[] bytes = AtomicFiles.readAtMost(in, MAX_FILE_BYTES);
            raw = new String(bytes, StandardCharsets.UTF_8);
        } catch (IOException e) {
            return new LoadOutcome(StoredState.errorState(STATUS_TEMPORARILY_UNAVAILABLE, 0L), false, true);
        }
        try {
            JSONObject envelope = new JSONObject(raw);
            if (envelope.optInt("v", -1) != ENVELOPE_VERSION) {
                quarantineCorruptCredentials();
                return new LoadOutcome(StoredState.errorState(STATUS_CORRUPT, 0L), true, false);
            }
            String ivB64 = optNonEmpty(envelope, "iv");
            String ctB64 = optNonEmpty(envelope, "ct");
            if (ivB64 == null || ctB64 == null) {
                quarantineCorruptCredentials();
                return new LoadOutcome(StoredState.errorState(STATUS_CORRUPT, 0L), true, false);
            }
            byte[] iv = Base64.getDecoder().decode(ivB64);
            byte[] ct = Base64.getDecoder().decode(ctB64);
            if (iv.length != GCM_IV_BYTES || ct.length == 0) {
                quarantineCorruptCredentials();
                return new LoadOutcome(StoredState.errorState(STATUS_CORRUPT, 0L), true, false);
            }
            byte[] plain = box.decrypt(iv, ct);
            JSONObject payload = new JSONObject(new String(plain, StandardCharsets.UTF_8));
            return new LoadOutcome(StoredState.fromStorageJson(payload), false, false);
        } catch (AEADBadTagException | KeyPermanentlyInvalidatedException
                | JSONException | IllegalArgumentException e) {
            quarantineCorruptCredentials();
            return new LoadOutcome(StoredState.errorState(STATUS_CORRUPT, 0L), true, false);
        } catch (UserNotAuthenticatedException e) {
            return new LoadOutcome(StoredState.errorState(STATUS_TEMPORARILY_UNAVAILABLE, 0L), false, true);
        } catch (Exception e) {
            if (isPermanentKeyFailure(e)) {
                quarantineCorruptCredentials();
                return new LoadOutcome(StoredState.errorState(STATUS_CORRUPT, 0L), true, false);
            }
            return new LoadOutcome(StoredState.errorState(STATUS_TEMPORARILY_UNAVAILABLE, 0L), false, true);
        }
    }

    boolean saveState(StoredState state) {
        if (state.isCompletelyEmpty()) {
            return deleteState();
        }
        try {
            byte[] plaintext = state.toStorageJson().toString().getBytes(StandardCharsets.UTF_8);
            byte[] ciphertext = box.encrypt(plaintext);
            byte[] iv = box.lastIv();
            if (iv == null || iv.length != GCM_IV_BYTES) {
                return false;
            }
            JSONObject envelope = new JSONObject();
            envelope.put("v", ENVELOPE_VERSION);
            envelope.put("iv", Base64.getEncoder().encodeToString(iv));
            envelope.put("ct", Base64.getEncoder().encodeToString(ciphertext));
            writeAtomicUtf8(credentialsFile, envelope.toString());
            return true;
        } catch (Exception e) {
            return false;
        }
    }

    boolean deleteState() {
        if (!credentialsFile.exists()) return true;
        return credentialsFile.delete();
    }

    TapRecord loadTap() {
        if (!tapFile.isFile()) return null;
        try (FileInputStream in = new FileInputStream(tapFile)) {
            byte[] bytes = AtomicFiles.readAtMost(in, MAX_FILE_BYTES);
            JSONObject obj = new JSONObject(new String(bytes, StandardCharsets.UTF_8));
            return TapRecord.fromStorageJson(obj);
        } catch (Exception e) {
            return null;
        }
    }

    boolean saveTap(TapRecord record) {
        try {
            writeAtomicUtf8(tapFile, record.toStorageJson().toString());
            return true;
        } catch (Exception e) {
            return false;
        }
    }

    boolean deleteTap() {
        if (!tapFile.exists()) return true;
        return tapFile.delete();
    }

    private void quarantineCorruptCredentials() {
        try {
            if (!credentialsFile.exists()) return;
            File corrupt = new File(dir, "credentials.enc.corrupt");
            if (corrupt.exists()) {
                //noinspection ResultOfMethodCallIgnored
                corrupt.delete();
            }
            if (!credentialsFile.renameTo(corrupt)) {
                //noinspection ResultOfMethodCallIgnored
                credentialsFile.delete();
            }
        } catch (Exception ignored) {
        }
    }

    private void writeAtomicUtf8(File target, String content) throws IOException {
        File parent = target.getParentFile();
        if (parent != null && !parent.isDirectory() && !parent.mkdirs()) {
            throw new IOException("Cannot create " + parent);
        }
        File tmp = new File(target.getPath() + ".tmp");
        byte[] bytes = content.getBytes(StandardCharsets.UTF_8);
        try (FileOutputStream out = new FileOutputStream(tmp)) {
            out.write(bytes);
            out.getFD().sync();
        }
        try {
            Files.move(tmp.toPath(), target.toPath(),
                    StandardCopyOption.REPLACE_EXISTING, StandardCopyOption.ATOMIC_MOVE);
        } catch (IOException e) {
            //noinspection ResultOfMethodCallIgnored
            tmp.delete();
            throw e;
        }
    }

    static boolean isPermanentKeyFailure(Throwable t) {
        boolean sawTransient = false;
        boolean sawPermanent = false;
        for (Throwable cur = t; cur != null; cur = cur.getCause()) {
            if (cur instanceof IOException || cur instanceof UserNotAuthenticatedException) {
                sawTransient = true;
                continue;
            }
            if (cur instanceof AEADBadTagException || cur instanceof KeyPermanentlyInvalidatedException) {
                sawPermanent = true;
                continue;
            }
            if (cur instanceof UnrecoverableKeyException) {
                String msg = cur.getMessage();
                if (msg != null && (msg.toLowerCase(Locale.ROOT).contains("missing")
                        || msg.toLowerCase(Locale.ROOT).contains("permanently invalidated"))) {
                    sawPermanent = true;
                } else {
                    sawTransient = true;
                }
                continue;
            }
            if (cur instanceof KeyStoreException || cur instanceof ProviderException) {
                String msg = cur.getMessage();
                if (msg != null && msg.toLowerCase(Locale.ROOT).contains("permanently invalidated")) {
                    sawPermanent = true;
                } else if (cur instanceof ProviderException) {
                    sawTransient = true;
                }
            }
        }
        return sawPermanent && !sawTransient;
    }

    private static String optNonEmpty(JSONObject obj, String key) {
        if (!obj.has(key) || obj.isNull(key)) return null;
        String value = obj.optString(key, "");
        return value.isEmpty() ? null : value;
    }

    static byte[] readBounded(java.io.InputStream in, int maxBytes) throws IOException {
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        byte[] buf = new byte[4096];
        int total = 0;
        int read;
        while ((read = in.read(buf)) >= 0) {
            total += read;
            if (total > maxBytes) {
                throw new IOException("Response exceeded " + maxBytes + " bytes");
            }
            out.write(buf, 0, read);
        }
        return out.toByteArray();
    }
}
