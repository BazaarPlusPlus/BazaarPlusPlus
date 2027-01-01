use anyhow::{anyhow, bail, Context as _};
use base64::{engine::general_purpose::URL_SAFE_NO_PAD, Engine as _};
#[cfg(any(not(target_os = "windows"), test))]
use ring::aead::{Aad, LessSafeKey, Nonce, UnboundKey, AES_256_GCM, NONCE_LEN};
use ring::rand::{SecureRandom as _, SystemRandom};
use serde::{Deserialize, Serialize};
use sha2::{Digest as _, Sha256};
#[cfg(not(target_os = "windows"))]
use std::sync::OnceLock;
use std::time::{SystemTime, UNIX_EPOCH};
use std::{
    collections::BTreeMap,
    fs,
    io::Write as _,
    path::{Path, PathBuf},
    sync::Mutex,
};

const AAD_CONTEXT: &[u8] = b"bpp-desktop-ghost-push-v1";
const INSTALLATION_FILE: &str = "installation.id";
const CREDENTIALS_FILE: &str = "credentials.enc";
const TAP_FILE: &str = "tap.json";
const DISABLE_MARKER_FILE: &str = "disable.pending";
const DISABLE_MARKER_PREFIX: &str = "disable-";
const DISABLE_MARKER_SUFFIX: &str = ".pending";
const UI_STATE_HINT_FILE: &str = "ui-state.json";
const BRIDGE_FILE: &str = "bridge.json";
#[cfg(not(target_os = "windows"))]
const MASTER_KEY_FILE: &str = "master.key";

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum StoredGrantStatus {
    #[default]
    None,
    Active,
    Conflict,
    Invalidated,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct PendingRevoke {
    pub installation_id: String,
    pub revoke_secret: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub generation: Option<String>,
}

#[derive(Clone, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct StoredGhostPushState {
    #[serde(default)]
    pub status: StoredGrantStatus,
    #[serde(default)]
    pub account_id: Option<String>,
    #[serde(default)]
    pub poll_token: Option<String>,
    #[serde(default)]
    pub generation: Option<String>,
    #[serde(default)]
    pub registration_version: i64,
    #[serde(default)]
    pub registered_at_ms: i64,
    #[serde(default)]
    pub expires_at_ms: i64,
    #[serde(default)]
    pub poll_interval_seconds: u64,
    #[serde(default)]
    pub cursor: Option<String>,
    #[serde(default)]
    pub revoke_secret: Option<String>,
    #[serde(default)]
    pub staged_revoke: Option<PendingRevoke>,
    #[serde(default)]
    pub pending_revokes: Vec<PendingRevoke>,
    #[serde(default)]
    pub opt_out_accounts: Vec<String>,
    #[serde(default)]
    pub daily_quotas: BTreeMap<String, u32>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub quota_account_id: Option<String>,
    #[serde(default)]
    pub quota_day: Option<String>,
    #[serde(default)]
    pub quota_used: u32,
    #[serde(default)]
    pub game_path: Option<String>,
    #[serde(default)]
    pub locale: Option<String>,
}

impl StoredGhostPushState {
    pub fn notification_locale(&self) -> &str {
        self.locale.as_deref().unwrap_or("zh-Hans")
    }

    pub fn is_opted_out(&self, account_id: &str) -> bool {
        self.opt_out_accounts.iter().any(|item| item == account_id)
    }

    pub fn set_opted_out(&mut self, account_id: &str, opted_out: bool) {
        let trimmed = account_id.trim();
        self.opt_out_accounts.retain(|item| item != trimmed);
        if opted_out && !trimmed.is_empty() {
            self.opt_out_accounts.push(trimmed.to_owned());
        }
    }

    pub fn quota_used_for(&self, account_id: &str, today: &str) -> u32 {
        if self.quota_day.as_deref() != Some(today) {
            return 0;
        }
        if let Some(&used) = self.daily_quotas.get(account_id) {
            return used;
        }
        if self.quota_account_id.as_deref() == Some(account_id) {
            return self.quota_used;
        }
        0
    }

    pub fn record_quota_used(&mut self, account_id: &str, today: &str) {
        if self.quota_day.as_deref() != Some(today) {
            self.daily_quotas.clear();
            self.quota_account_id = None;
            self.quota_used = 0;
            self.quota_day = Some(today.to_owned());
        } else if let Some(legacy_acct) = self.quota_account_id.take() {
            if self.quota_used > 0 {
                let entry = self.daily_quotas.entry(legacy_acct).or_insert(0);
                *entry = (*entry).max(self.quota_used);
            }
            self.quota_used = 0;
        }
        let count = self.daily_quotas.entry(account_id.to_owned()).or_insert(0);
        *count = count.saturating_add(1);
    }

    pub fn enqueue_revoke(&mut self, entry: PendingRevoke) {
        if entry.installation_id.is_empty() || entry.revoke_secret.is_empty() {
            return;
        }
        if let Some(existing) = self.pending_revokes.iter_mut().find(|existing| {
            existing.installation_id == entry.installation_id
                && existing.revoke_secret == entry.revoke_secret
        }) {
            if existing.generation.is_none() && entry.generation.is_some() {
                existing.generation = entry.generation;
            }
            return;
        }
        self.pending_revokes.push(entry);
    }

    pub fn flush_active_and_staged_to_revokes(&mut self, installation_id: &str) {
        if let Some(staged) = self.staged_revoke.take() {
            self.enqueue_revoke(staged);
        }
        if let Some(secret) = self.revoke_secret.take() {
            let gen = self.generation.take();
            self.enqueue_revoke(PendingRevoke {
                installation_id: installation_id.to_owned(),
                revoke_secret: secret,
                generation: gen,
            });
        }
        self.status = StoredGrantStatus::None;
        self.account_id = None;
        self.poll_token = None;
        self.generation = None;
        self.registration_version = 0;
        self.registered_at_ms = 0;
        self.expires_at_ms = 0;
        self.cursor = None;
    }
}

#[derive(Serialize)]
struct DisableMarkerPayload {
    #[serde(skip_serializing_if = "Option::is_none")]
    opt_out_account_id: Option<String>,
}

#[derive(Clone, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
struct UiStateHintPayload {
    #[serde(default)]
    opt_out_accounts: Vec<String>,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct ClaimedDisableMarker {
    pub path: PathBuf,
    pub opt_out_account_id: Option<String>,
}

#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct PendingDisableScan {
    pub claimed: Vec<ClaimedDisableMarker>,
    pub has_unreadable: bool,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct TapRecord {
    pub tap_id: String,
    pub locator: String,
    pub account_id: String,
    pub tapped_at_ms: i64,
    pub expires_at_ms: i64,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct BridgeEndpoint {
    pub port: u16,
    pub token: String,
    pub pid: u32,
}

pub trait SecretCipher: Send + Sync {
    fn seal(&self, plaintext: &[u8]) -> anyhow::Result<Vec<u8>>;
    fn open(&self, ciphertext: &[u8]) -> anyhow::Result<Vec<u8>>;
}

#[cfg(any(not(target_os = "windows"), test))]
pub struct AesGcmCipher {
    key_bytes: [u8; 32],
    rng: SystemRandom,
}

#[cfg(any(not(target_os = "windows"), test))]
impl AesGcmCipher {
    pub fn from_key(key_bytes: [u8; 32]) -> Self {
        Self {
            key_bytes,
            rng: SystemRandom::new(),
        }
    }

    #[cfg(test)]
    pub fn new_random() -> anyhow::Result<Self> {
        let rng = SystemRandom::new();
        let mut key = [0u8; 32];
        rng.fill(&mut key)
            .map_err(|_| anyhow!("CSPRNG failed to generate AES-256 key"))?;
        Ok(Self {
            key_bytes: key,
            rng,
        })
    }
}

#[cfg(any(not(target_os = "windows"), test))]
impl SecretCipher for AesGcmCipher {
    fn seal(&self, plaintext: &[u8]) -> anyhow::Result<Vec<u8>> {
        let mut nonce_bytes = [0u8; NONCE_LEN];
        self.rng
            .fill(&mut nonce_bytes)
            .map_err(|_| anyhow!("CSPRNG failed to generate AES-GCM nonce"))?;
        let unbound = UnboundKey::new(&AES_256_GCM, &self.key_bytes)
            .map_err(|_| anyhow!("Invalid AES-256-GCM key"))?;
        let key = LessSafeKey::new(unbound);
        let mut in_out = plaintext.to_vec();
        key.seal_in_place_append_tag(
            Nonce::assume_unique_for_key(nonce_bytes),
            Aad::from(AAD_CONTEXT),
            &mut in_out,
        )
        .map_err(|_| anyhow!("AES-256-GCM seal failed"))?;
        let mut out = Vec::with_capacity(1 + NONCE_LEN + in_out.len());
        out.push(1u8);
        out.extend_from_slice(&nonce_bytes);
        out.append(&mut in_out);
        Ok(out)
    }

    fn open(&self, ciphertext: &[u8]) -> anyhow::Result<Vec<u8>> {
        if ciphertext.len() < 1 + NONCE_LEN + 16 || ciphertext[0] != 1u8 {
            bail!("Unsupported or truncated Ghost Push credential ciphertext");
        }
        let mut nonce_bytes = [0u8; NONCE_LEN];
        nonce_bytes.copy_from_slice(&ciphertext[1..1 + NONCE_LEN]);
        let mut buf = ciphertext[1 + NONCE_LEN..].to_vec();
        let unbound = UnboundKey::new(&AES_256_GCM, &self.key_bytes)
            .map_err(|_| anyhow!("Invalid AES-256-GCM key"))?;
        let key = LessSafeKey::new(unbound);
        let plain = key
            .open_in_place(
                Nonce::assume_unique_for_key(nonce_bytes),
                Aad::from(AAD_CONTEXT),
                &mut buf,
            )
            .map_err(|_| anyhow!("AES-256-GCM authentication failed"))?;
        Ok(plain.to_vec())
    }
}

#[cfg(not(target_os = "windows"))]
struct UnixLazyAesGcmCipher {
    dir: PathBuf,
    cached: OnceLock<AesGcmCipher>,
}

#[cfg(not(target_os = "windows"))]
impl UnixLazyAesGcmCipher {
    fn new(dir: PathBuf) -> Self {
        Self {
            dir,
            cached: OnceLock::new(),
        }
    }

    fn cipher(&self) -> anyhow::Result<&AesGcmCipher> {
        if let Some(existing) = self.cached.get() {
            return Ok(existing);
        }
        ensure_private_dir(&self.dir)?;
        let key_bytes = load_or_create_unix_master_key(&self.dir)?;
        let _ = self.cached.set(AesGcmCipher::from_key(key_bytes));
        Ok(self.cached.get().expect("cipher initialized"))
    }
}

#[cfg(not(target_os = "windows"))]
impl SecretCipher for UnixLazyAesGcmCipher {
    fn seal(&self, plaintext: &[u8]) -> anyhow::Result<Vec<u8>> {
        self.cipher()?.seal(plaintext)
    }

    fn open(&self, ciphertext: &[u8]) -> anyhow::Result<Vec<u8>> {
        self.cipher()?.open(ciphertext)
    }
}

#[cfg(target_os = "windows")]
struct WindowsDpapiCipher;

#[cfg(target_os = "windows")]
impl SecretCipher for WindowsDpapiCipher {
    fn seal(&self, plaintext: &[u8]) -> anyhow::Result<Vec<u8>> {
        use windows::Win32::{
            Foundation::{LocalFree, HLOCAL},
            Security::Cryptography::{
                CryptProtectData, CRYPTPROTECT_UI_FORBIDDEN, CRYPT_INTEGER_BLOB,
            },
        };

        let input = CRYPT_INTEGER_BLOB {
            cbData: u32::try_from(plaintext.len()).context("DPAPI input too large")?,
            pbData: plaintext.as_ptr().cast_mut(),
        };
        let entropy = CRYPT_INTEGER_BLOB {
            cbData: u32::try_from(AAD_CONTEXT.len()).context("DPAPI entropy too large")?,
            pbData: AAD_CONTEXT.as_ptr().cast_mut(),
        };
        let mut output = CRYPT_INTEGER_BLOB::default();
        // SAFETY: `input` and `entropy` point to valid slices outliving the synchronous Win32 call;
        // `output.pbData` is allocated by Windows and freed immediately below with `LocalFree`.
        unsafe {
            CryptProtectData(
                &input,
                None,
                Some(&entropy),
                None,
                None,
                CRYPTPROTECT_UI_FORBIDDEN,
                &mut output,
            )
            .context("CryptProtectData failed")?;
            let bytes = std::slice::from_raw_parts(output.pbData, output.cbData as usize).to_vec();
            let _ = LocalFree(Some(HLOCAL(output.pbData.cast())));
            Ok(bytes)
        }
    }

    fn open(&self, ciphertext: &[u8]) -> anyhow::Result<Vec<u8>> {
        use windows::Win32::{
            Foundation::{LocalFree, HLOCAL},
            Security::Cryptography::{
                CryptUnprotectData, CRYPTPROTECT_UI_FORBIDDEN, CRYPT_INTEGER_BLOB,
            },
        };

        if ciphertext.is_empty() {
            bail!("Empty DPAPI ciphertext");
        }
        let input = CRYPT_INTEGER_BLOB {
            cbData: u32::try_from(ciphertext.len()).context("DPAPI ciphertext too large")?,
            pbData: ciphertext.as_ptr().cast_mut(),
        };
        let entropy = CRYPT_INTEGER_BLOB {
            cbData: u32::try_from(AAD_CONTEXT.len()).context("DPAPI entropy too large")?,
            pbData: AAD_CONTEXT.as_ptr().cast_mut(),
        };
        let mut output = CRYPT_INTEGER_BLOB::default();
        // SAFETY: `input` and `entropy` point to valid slices outliving the synchronous Win32 call;
        // `output.pbData` is allocated by Windows and freed immediately below with `LocalFree`.
        unsafe {
            CryptUnprotectData(
                &input,
                None,
                Some(&entropy),
                None,
                None,
                CRYPTPROTECT_UI_FORBIDDEN,
                &mut output,
            )
            .context("CryptUnprotectData failed")?;
            let bytes = std::slice::from_raw_parts(output.pbData, output.cbData as usize).to_vec();
            let _ = LocalFree(Some(HLOCAL(output.pbData.cast())));
            Ok(bytes)
        }
    }
}

pub fn build_platform_cipher(dir: &Path) -> anyhow::Result<Box<dyn SecretCipher>> {
    #[cfg(target_os = "windows")]
    {
        let _ = dir;
        Ok(Box::new(WindowsDpapiCipher))
    }
    #[cfg(not(target_os = "windows"))]
    {
        ensure_private_dir(dir)?;
        Ok(Box::new(UnixLazyAesGcmCipher::new(dir.to_path_buf())))
    }
}

#[cfg(not(target_os = "windows"))]
fn load_or_create_unix_master_key(dir: &Path) -> anyhow::Result<[u8; 32]> {
    let file_key_path = dir.join(MASTER_KEY_FILE);
    let credentials_path = dir.join(CREDENTIALS_FILE);

    #[cfg(target_os = "macos")]
    if has_apple_team_signature() {
        const SERVICE: &str = "com.bazaarplusplus.bppinstaller.ghost-push";
        const ACCOUNT: &str = "master-key-v1";
        const ERR_SEC_ITEM_NOT_FOUND: i32 = -25300;

        match security_framework::passwords::get_generic_password(SERVICE, ACCOUNT) {
            Ok(existing) => {
                return <[u8; 32]>::try_from(existing.as_slice())
                    .map_err(|_| anyhow!("Invalid Ghost Push Keychain master key length"));
            }
            Err(err) if err.code() == ERR_SEC_ITEM_NOT_FOUND => {
                if file_key_path.exists() {
                    let bytes =
                        fs::read(&file_key_path).context("Failed to read existing master.key")?;
                    return <[u8; 32]>::try_from(bytes.as_slice())
                        .map_err(|_| anyhow!("Corrupt Ghost Push master.key length"));
                }
                if credentials_path.exists() {
                    bail!(
                        "Ghost Push credentials.enc exists but Keychain master key was not found"
                    );
                }
                let rng = SystemRandom::new();
                let mut fresh = [0u8; 32];
                rng.fill(&mut fresh)
                    .map_err(|_| anyhow!("CSPRNG failed to mint Keychain key"))?;
                security_framework::passwords::set_generic_password(SERVICE, ACCOUNT, &fresh)
                    .context("Failed to store Ghost Push master key in Keychain")?;
                return Ok(fresh);
            }
            Err(err) => {
                return Err(anyhow!(
                    "Keychain master key temporarily unavailable: {err}"
                ));
            }
        }
    }

    match fs::read(&file_key_path) {
        Ok(bytes) => <[u8; 32]>::try_from(bytes.as_slice())
            .map_err(|_| anyhow!("Corrupt Ghost Push master.key length")),
        Err(err) if err.kind() == std::io::ErrorKind::NotFound => {
            if credentials_path.exists() {
                bail!("Ghost Push credentials.enc exists without master.key");
            }
            let rng = SystemRandom::new();
            let mut fresh = [0u8; 32];
            rng.fill(&mut fresh)
                .map_err(|_| anyhow!("CSPRNG failed to mint master key"))?;
            write_private_atomic(&file_key_path, &fresh)?;
            Ok(fresh)
        }
        Err(err) => Err(err).context("Failed to read Ghost Push master.key"),
    }
}

#[cfg(target_os = "macos")]
fn has_apple_team_signature() -> bool {
    let Ok(exe) = std::env::current_exe() else {
        return false;
    };
    if !exe.to_string_lossy().contains(".app/Contents/MacOS/") {
        return false;
    }
    let Ok(output) = std::process::Command::new("/usr/bin/codesign")
        .args(["-dv", exe.to_string_lossy().as_ref()])
        .output()
    else {
        return false;
    };
    let stderr = String::from_utf8_lossy(&output.stderr);
    stderr
        .lines()
        .any(|line| line.starts_with("TeamIdentifier=") && line != "TeamIdentifier=not set")
}

pub struct GhostPushStore {
    dir: PathBuf,
    cipher: Box<dyn SecretCipher>,
    file_lock: Mutex<()>,
}

impl GhostPushStore {
    pub fn new(dir: PathBuf, cipher: Box<dyn SecretCipher>) -> Self {
        Self {
            dir,
            cipher,
            file_lock: Mutex::new(()),
        }
    }

    pub fn get_or_create_installation_id(&self) -> anyhow::Result<String> {
        let _guard = self
            .file_lock
            .lock()
            .expect("ghost push store lock poisoned");
        ensure_private_dir(&self.dir)?;
        let path = self.dir.join(INSTALLATION_FILE);
        match fs::read_to_string(&path) {
            Ok(raw) => {
                let trimmed = raw.trim();
                if is_valid_desktop_installation_id(trimmed) {
                    return Ok(trimmed.to_owned());
                }
                bail!("Corrupt desktop Ghost Push installation.id on disk");
            }
            Err(err) if err.kind() == std::io::ErrorKind::NotFound => {}
            Err(err) => return Err(err).context("Failed to read Ghost Push installation.id"),
        }
        let rng = SystemRandom::new();
        let mut bytes = [0u8; 16];
        rng.fill(&mut bytes)
            .map_err(|_| anyhow!("CSPRNG failed to generate installation id"))?;
        let mut id = String::with_capacity(33);
        id.push('d');
        for byte in bytes {
            use std::fmt::Write as _;
            let _ = write!(&mut id, "{byte:02x}");
        }
        write_private_atomic(&path, id.as_bytes())?;
        Ok(id)
    }

    pub fn load_state(&self) -> anyhow::Result<StoredGhostPushState> {
        let _guard = self
            .file_lock
            .lock()
            .expect("ghost push store lock poisoned");
        let path = self.dir.join(CREDENTIALS_FILE);
        let bytes = match fs::read(&path) {
            Ok(bytes) => bytes,
            Err(err) if err.kind() == std::io::ErrorKind::NotFound => {
                return Ok(StoredGhostPushState::default());
            }
            Err(err) => return Err(err).context("Failed to read Ghost Push credentials"),
        };
        let plain = self.cipher.open(&bytes)?;
        serde_json::from_slice(&plain).context("Failed to parse Ghost Push credentials")
    }

    pub fn save_state(&self, state: &StoredGhostPushState) -> anyhow::Result<()> {
        let _guard = self
            .file_lock
            .lock()
            .expect("ghost push store lock poisoned");
        ensure_private_dir(&self.dir)?;
        let json = serde_json::to_vec(state).context("Failed to serialize Ghost Push state")?;
        let sealed = self.cipher.seal(&json)?;
        write_private_atomic(&self.dir.join(CREDENTIALS_FILE), &sealed)?;
        let hint = UiStateHintPayload {
            opt_out_accounts: state.opt_out_accounts.clone(),
        };
        if let Ok(hint_bytes) = serde_json::to_vec(&hint) {
            let _ = write_private_atomic(&self.dir.join(UI_STATE_HINT_FILE), &hint_bytes);
        }
        Ok(())
    }

    pub fn load_tap(&self) -> anyhow::Result<Option<TapRecord>> {
        let _guard = self
            .file_lock
            .lock()
            .expect("ghost push store lock poisoned");
        let path = self.dir.join(TAP_FILE);
        let bytes = match fs::read(&path) {
            Ok(bytes) => bytes,
            Err(err) if err.kind() == std::io::ErrorKind::NotFound => return Ok(None),
            Err(err) => return Err(err).context("Failed to read Ghost Push tap record"),
        };
        let tap: TapRecord =
            serde_json::from_slice(&bytes).context("Failed to parse Ghost Push tap record")?;
        Ok(Some(tap))
    }

    pub fn save_tap(&self, tap: &TapRecord) -> anyhow::Result<()> {
        let _guard = self
            .file_lock
            .lock()
            .expect("ghost push store lock poisoned");
        ensure_private_dir(&self.dir)?;
        let bytes = serde_json::to_vec(tap).context("Failed to serialize Ghost Push tap")?;
        write_private_atomic(&self.dir.join(TAP_FILE), &bytes)
    }

    pub fn clear_tap(&self) -> anyhow::Result<()> {
        let _guard = self
            .file_lock
            .lock()
            .expect("ghost push store lock poisoned");
        remove_if_exists(&self.dir.join(TAP_FILE))
    }

    #[cfg(test)]
    pub fn has_pending_disable(&self) -> bool {
        let _guard = self
            .file_lock
            .lock()
            .expect("ghost push store lock poisoned");
        let (paths, has_unreadable) = self.scan_disable_marker_paths_locked();
        !paths.is_empty() || has_unreadable
    }

    /// Claim only readable, recognized markers. Any malformed payload or scan error
    /// (except a missing file) pauses delivery and leaves the marker for recovery.
    pub fn read_pending_disables(&self) -> PendingDisableScan {
        let _guard = self
            .file_lock
            .lock()
            .expect("ghost push store lock poisoned");
        let (paths, mut has_unreadable) = self.scan_disable_marker_paths_locked();
        let mut claimed = Vec::with_capacity(paths.len());
        for path in paths {
            let opt_out = match fs::read(&path) {
                Ok(bytes) if matches!(bytes.trim_ascii(), b"" | b"1") => None,
                Ok(bytes) => {
                    // Both writers use {} for sign-out. A malformed account opt-out must
                    // never be acknowledged as a sign-out and removed.
                    let Ok(serde_json::Value::Object(marker)) = serde_json::from_slice(&bytes)
                    else {
                        has_unreadable = true;
                        continue;
                    };
                    match marker.get("opt_out_account_id") {
                        None if marker.is_empty() => None,
                        Some(serde_json::Value::String(id)) if !id.trim().is_empty() => {
                            Some(id.trim().to_owned())
                        }
                        _ => {
                            has_unreadable = true;
                            continue;
                        }
                    }
                }
                Err(err) if err.kind() == std::io::ErrorKind::NotFound => continue,
                Err(_) => {
                    has_unreadable = true;
                    continue;
                }
            };
            claimed.push(ClaimedDisableMarker {
                path,
                opt_out_account_id: opt_out,
            });
        }
        PendingDisableScan {
            claimed,
            has_unreadable,
        }
    }

    pub fn mark_pending_disable(&self, opt_out_account_id: Option<&str>) -> anyhow::Result<()> {
        let _guard = self
            .file_lock
            .lock()
            .expect("ghost push store lock poisoned");
        ensure_private_dir(&self.dir)?;
        let payload = DisableMarkerPayload {
            opt_out_account_id: opt_out_account_id
                .map(str::trim)
                .filter(|id| !id.is_empty())
                .map(str::to_owned),
        };
        let bytes = serde_json::to_vec(&payload)
            .context("Failed to serialize Ghost Push disable marker")?;
        let now_ms = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .ok()
            .map_or(0u128, |d| d.as_millis());
        let rng = SystemRandom::new();
        let mut rand_bytes = [0u8; 8];
        rng.fill(&mut rand_bytes)
            .map_err(|_| anyhow!("CSPRNG failed to generate disable marker suffix"))?;
        let mut suffix = String::with_capacity(16);
        for b in rand_bytes {
            use std::fmt::Write as _;
            let _ = write!(&mut suffix, "{b:02x}");
        }
        let filename =
            format!("{DISABLE_MARKER_PREFIX}{now_ms:013}-{suffix}{DISABLE_MARKER_SUFFIX}");
        write_private_atomic(&self.dir.join(filename), &bytes)
    }

    pub fn remove_claimed_disables(&self, claimed: &[ClaimedDisableMarker]) -> anyhow::Result<()> {
        let _guard = self
            .file_lock
            .lock()
            .expect("ghost push store lock poisoned");
        for item in claimed {
            remove_if_exists(&item.path)?;
        }
        Ok(())
    }

    pub fn write_bridge_endpoint(&self, endpoint: &BridgeEndpoint) -> anyhow::Result<()> {
        let _guard = self
            .file_lock
            .lock()
            .expect("ghost push store lock poisoned");
        ensure_private_dir(&self.dir)?;
        let bytes =
            serde_json::to_vec(endpoint).context("Failed to serialize Ghost Push bridge")?;
        write_private_atomic(&self.dir.join(BRIDGE_FILE), &bytes)
    }

    pub fn clear_bridge_endpoint(&self) -> anyhow::Result<()> {
        let _guard = self
            .file_lock
            .lock()
            .expect("ghost push store lock poisoned");
        remove_if_exists(&self.dir.join(BRIDGE_FILE))
    }

    fn scan_disable_marker_paths_locked(&self) -> (Vec<PathBuf>, bool) {
        let entries = match fs::read_dir(&self.dir) {
            Ok(entries) => entries,
            Err(err) if err.kind() == std::io::ErrorKind::NotFound => {
                return (Vec::new(), false);
            }
            Err(_) => {
                return (Vec::new(), true);
            }
        };
        let mut paths = Vec::new();
        let mut has_unreadable = false;
        for entry_res in entries {
            let Ok(entry) = entry_res else {
                has_unreadable = true;
                continue;
            };
            let path = entry.path();
            let name_os = entry.file_name();
            let Some(name) = name_os.to_str() else {
                continue;
            };
            let is_marker = name == DISABLE_MARKER_FILE
                || (name.starts_with(DISABLE_MARKER_PREFIX)
                    && name.ends_with(DISABLE_MARKER_SUFFIX));
            if !is_marker {
                continue;
            }
            match fs::symlink_metadata(&path) {
                Ok(meta) if meta.is_file() => paths.push(path),
                Ok(_) => {
                    has_unreadable = true;
                }
                Err(err) if err.kind() == std::io::ErrorKind::NotFound => continue,
                Err(_) => {
                    has_unreadable = true;
                }
            }
        }
        paths.sort();
        (paths, has_unreadable)
    }
}

pub fn generate_secret_token() -> anyhow::Result<String> {
    let rng = SystemRandom::new();
    let mut bytes = [0u8; 32];
    rng.fill(&mut bytes)
        .map_err(|_| anyhow!("CSPRNG failed to generate secret token"))?;
    Ok(URL_SAFE_NO_PAD.encode(bytes))
}

pub fn generate_opaque_tap_id() -> anyhow::Result<String> {
    let rng = SystemRandom::new();
    let mut bytes = [0u8; 16];
    rng.fill(&mut bytes)
        .map_err(|_| anyhow!("CSPRNG failed to generate tap id"))?;
    Ok(URL_SAFE_NO_PAD.encode(bytes))
}

pub fn sha256_hex(input: &str) -> String {
    let digest = Sha256::digest(input.as_bytes());
    let mut hex = String::with_capacity(64);
    for byte in digest {
        use std::fmt::Write as _;
        let _ = write!(&mut hex, "{byte:02x}");
    }
    hex
}

fn is_valid_desktop_installation_id(value: &str) -> bool {
    value.len() == 33
        && value.starts_with('d')
        && value[1..]
            .bytes()
            .all(|b| b.is_ascii_digit() || (b'a'..=b'f').contains(&b))
}

fn ensure_private_dir(dir: &Path) -> anyhow::Result<()> {
    fs::create_dir_all(dir)
        .with_context(|| format!("Failed to create Ghost Push directory {}", dir.display()))?;
    #[cfg(unix)]
    {
        use std::os::unix::fs::PermissionsExt as _;
        let _ = fs::set_permissions(dir, fs::Permissions::from_mode(0o700));
    }
    Ok(())
}

fn write_private_atomic(path: &Path, bytes: &[u8]) -> anyhow::Result<()> {
    let parent = path
        .parent()
        .ok_or_else(|| anyhow!("Target path has no parent directory: {}", path.display()))?;
    let mut temp = tempfile::NamedTempFile::new_in(parent)
        .with_context(|| format!("Failed to create temp file in {}", parent.display()))?;
    #[cfg(unix)]
    {
        use std::os::unix::fs::PermissionsExt as _;
        temp.as_file()
            .set_permissions(fs::Permissions::from_mode(0o600))
            .context("Failed to tighten temp file permissions")?;
    }
    temp.write_all(bytes)
        .context("Failed to write Ghost Push file contents")?;
    temp.as_file()
        .sync_all()
        .context("Failed to sync Ghost Push temp file")?;
    temp.persist(path)
        .map_err(|err| err.error)
        .with_context(|| format!("Failed to persist {}", path.display()))?;
    Ok(())
}

fn remove_if_exists(path: &Path) -> anyhow::Result<()> {
    match fs::remove_file(path) {
        Ok(()) => Ok(()),
        Err(err) if err.kind() == std::io::ErrorKind::NotFound => Ok(()),
        Err(err) => Err(err).with_context(|| format!("Failed to remove {}", path.display())),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn aes_gcm_cipher_roundtrips_and_rejects_tampering_or_wrong_key() {
        let cipher = AesGcmCipher::from_key([0x42; 32]);
        let other = AesGcmCipher::from_key([0x24; 32]);
        let plaintext = br#"{"account_id":"9001","poll_token":"bppp1.secret"}"#;
        let mut sealed = cipher.seal(plaintext).unwrap();
        assert_ne!(sealed.as_slice(), plaintext);
        assert_eq!(cipher.open(&sealed).unwrap(), plaintext);
        assert!(other.open(&sealed).is_err());

        let last = sealed.len() - 1;
        sealed[last] ^= 0x01;
        assert!(cipher.open(&sealed).is_err());
        assert!(cipher.open(&[1u8; 10]).is_err());
    }

    #[cfg(target_os = "windows")]
    #[test]
    fn windows_dpapi_cipher_roundtrips_and_rejects_tampering() {
        let cipher = WindowsDpapiCipher;
        let plaintext = br#"{"account_id":"9001","poll_token":"bppp1.dpapi"}"#;
        let mut sealed = cipher.seal(plaintext).unwrap();
        assert_ne!(sealed.as_slice(), plaintext);
        assert_eq!(cipher.open(&sealed).unwrap(), plaintext);
        let mid = sealed.len() / 2;
        sealed[mid] ^= 0xff;
        assert!(cipher.open(&sealed).is_err());
        assert!(cipher.open(&[]).is_err());
    }

    #[test]
    fn older_grants_default_to_simplified_chinese() {
        let state: StoredGhostPushState =
            serde_json::from_str(r#"{"status":"active","account_id":"701"}"#).unwrap();
        assert_eq!(state.notification_locale(), "zh-Hans");
    }

    #[test]
    fn malformed_disable_markers_survive_cleanup_while_legacy_sign_out_is_claimed() {
        let dir = tempfile::tempdir().unwrap();
        let store = GhostPushStore::new(
            dir.path().to_path_buf(),
            Box::new(AesGcmCipher::new_random().unwrap()),
        );
        let legacy = dir.path().join("disable.pending");
        let damaged = dir.path().join("disable-account-a.pending");
        for bytes in [b"".as_slice(), b"1\n", b"{}"] {
            fs::write(&legacy, bytes).unwrap();
            let scan = store.read_pending_disables();
            assert!(!scan.has_unreadable);
            assert_eq!(scan.claimed.len(), 1);
            assert_eq!(scan.claimed[0].opt_out_account_id, None);
        }
        for text in [
            r#"{"opt_out_account_id":"acct-A"#,
            r#"{"opt_out_account_id":43}"#,
            r#"{"opt_out_account_id":null}"#,
            "[]",
            r#"{"opt_out_account_id":"  "}"#,
            r#"{"unexpected":"acct-A"}"#,
            "garbage",
        ] {
            fs::write(&damaged, text).unwrap();
            let scan = store.read_pending_disables();
            assert!(scan.has_unreadable);
            assert!(scan.claimed.iter().all(|marker| marker.path != damaged));
            store.remove_claimed_disables(&scan.claimed).unwrap();
            assert_eq!(fs::read_to_string(&damaged).unwrap(), text);
        }
        fs::write(&damaged, r#"{"opt_out_account_id":"acct-A"}"#).unwrap();
        let scan = store.read_pending_disables();
        assert!(!scan.has_unreadable);
        assert_eq!(
            scan.claimed[0].opt_out_account_id.as_deref(),
            Some("acct-A")
        );
    }

    #[test]
    fn store_persists_multi_account_disable_markers_without_overwrite_or_eviction() {
        let dir = tempfile::tempdir().unwrap();
        let store = GhostPushStore::new(
            dir.path().to_path_buf(),
            Box::new(AesGcmCipher::new_random().unwrap()),
        );
        let id1 = store.get_or_create_installation_id().unwrap();
        let id2 = store.get_or_create_installation_id().unwrap();
        assert_eq!(id1, id2);
        assert_eq!(id1.len(), 33);
        assert!(id1.starts_with('d'));

        assert!(store.read_pending_disables().claimed.is_empty());
        store.mark_pending_disable(Some("9007")).unwrap();
        // Subsequent sign-out marker (None) and another account opt-out ("9008") MUST NOT overwrite "9007"!
        store.mark_pending_disable(None).unwrap();
        store.mark_pending_disable(Some("9008")).unwrap();
        fs::write(dir.path().join(DISABLE_MARKER_FILE), b"1").unwrap();

        let scan = store.read_pending_disables();
        assert!(!scan.has_unreadable);
        assert_eq!(scan.claimed.len(), 4);
        let opt_outs: Vec<Option<String>> = scan
            .claimed
            .iter()
            .map(|c| c.opt_out_account_id.clone())
            .collect();
        assert!(opt_outs.contains(&Some("9007".to_owned())));
        assert!(opt_outs.contains(&Some("9008".to_owned())));
        assert!(opt_outs.contains(&None));

        // Write one more marker AFTER claiming; removing `scan.claimed` MUST leave the new marker intact!
        store.mark_pending_disable(Some("9009")).unwrap();
        store.remove_claimed_disables(&scan.claimed).unwrap();
        let remaining = store.read_pending_disables();
        assert!(!remaining.has_unreadable);
        assert_eq!(remaining.claimed.len(), 1);
        assert_eq!(
            remaining.claimed[0].opt_out_account_id.as_deref(),
            Some("9009")
        );
        store.remove_claimed_disables(&remaining.claimed).unwrap();
        assert!(store.read_pending_disables().claimed.is_empty());

        // Verify >16 opt-out accounts and >16 pending revokes are NEVER silently evicted!
        let mut state = StoredGhostPushState::default();
        for idx in 0..25 {
            state.set_opted_out(&format!("acct-{idx}"), true);
            state.enqueue_revoke(PendingRevoke {
                installation_id: id1.clone(),
                revoke_secret: format!("secret-{idx:02}-0123456789abcdef"),
                generation: None,
            });
        }
        assert!(state.is_opted_out("acct-0"));
        assert_eq!(state.opt_out_accounts.len(), 25);
        assert_eq!(state.pending_revokes.len(), 25);

        #[cfg(unix)]
        {
            use std::os::unix::fs::PermissionsExt as _;
            let mode = fs::metadata(dir.path().join(INSTALLATION_FILE))
                .unwrap()
                .permissions()
                .mode()
                & 0o777;
            assert_eq!(mode, 0o600);
        }
    }
}
