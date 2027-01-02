use anyhow::Context as _;
use std::fs::Metadata;
use std::io;
use std::path::{Path, PathBuf};

use serde::Serialize;

use crate::config::BAZAAR_DATA_DIRECTORY;
use crate::services::action_error::ActionError;
use crate::services::bepinex::{ensure_valid_game_path, remove_dir_with_retry};
use crate::services::data_maintenance::DataMaintenanceLock;
use crate::services::game_process::{
    ensure_game_stopped_with, GameProcessProbe, GameStoppedOperation, SystemGameProcessProbe,
};

const LEGACY_ROOT_ERR_UNKNOWN: &str = "legacy_root_unknown";

/// The installed contract can lack `dataRootDirectoryName`, which requires a reinstall.
pub(crate) const INSTALLED_HISTORY_DATABASE_CONTRACT: &str =
    "BepInEx/plugins/BazaarPlusPlus.history-database.json";

/// One Legacy Root. [`LegacyRoot::ALL`] is the only list of them in the
/// installer; it never contains the current Data Root.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, specta::Type)]
pub enum LegacyRoot {
    #[serde(rename = "BazaarPlusPlus")]
    Original,
    #[serde(rename = "BazaarPlusPlusV4")]
    V4,
    #[serde(rename = "BazaarPlusPlusV5")]
    V5,
    #[serde(rename = "BazaarPlusPlusV6")]
    V6,
}

impl LegacyRoot {
    pub(crate) const ALL: [Self; 4] = [Self::Original, Self::V4, Self::V5, Self::V6];

    pub(crate) fn directory_name(self) -> &'static str {
        match self {
            Self::Original => "BazaarPlusPlus",
            Self::V4 => "BazaarPlusPlusV4",
            Self::V5 => "BazaarPlusPlusV5",
            Self::V6 => "BazaarPlusPlusV6",
        }
    }

    pub(crate) fn from_directory_name(name: &str) -> Option<Self> {
        Self::ALL
            .into_iter()
            .find(|root| root.directory_name() == name)
    }

    pub(crate) fn path_in(self, game_path: &Path) -> PathBuf {
        game_path.join(self.directory_name())
    }
}

/// One Legacy Root present in the selected game directory, measured without
/// following symbolic links. A file with more than one hard link is counted in
/// `size_bytes` and in `hard_linked_file_count`: deleting the root frees its
/// blocks only when no other link remains, so the size is an upper bound on
/// what deletion reclaims.
#[derive(Clone, Debug, PartialEq, Eq, Serialize, specta::Type)]
pub struct LegacyDataRoot {
    pub name: LegacyRoot,
    pub size_bytes: u64,
    pub file_count: u64,
    pub hard_linked_file_count: u64,
    /// Entries whose metadata or contents could not be read; their size is
    /// missing from `size_bytes`.
    pub unreadable_entry_count: u64,
}

/// Which Data Root the installed mod writes, from its Payload contract file.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, specta::Type)]
#[serde(rename_all = "snake_case")]
pub enum InstalledModDataRoot {
    /// The contract names `BAZAAR_DATA_DIRECTORY`.
    Current,
    /// The contract is missing, unreadable, has no `dataRootDirectoryName`, or
    /// names another directory: the installed mod predates the current Data
    /// Root and must be reinstalled.
    ReinstallRequired,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, specta::Type)]
pub struct LegacyDataState {
    pub game_path: Option<String>,
    pub roots: Vec<LegacyDataRoot>,
    pub installed_mod_data_root: InstalledModDataRoot,
}

/// What the History unavailable guidance needs to know about the Legacy
/// Roots: which exist, never their size. Reading it stats the root
/// paths and reads the installed mod's contract file; it never walks into a
/// root.
#[derive(Clone, Debug, PartialEq, Eq, Serialize, specta::Type)]
pub struct LegacyDataPresence {
    pub game_path: Option<String>,
    /// The Legacy Roots present as real directories, in [`LegacyRoot::ALL`]
    /// order.
    pub roots: Vec<LegacyRoot>,
    pub installed_mod_data_root: InstalledModDataRoot,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, specta::Type)]
pub struct DeleteLegacyRootResult {
    /// False when the root was already gone: nothing was deleted.
    pub removed: bool,
    pub state: LegacyDataState,
}

impl LegacyDataState {
    pub(crate) fn without_game() -> Self {
        Self {
            game_path: None,
            roots: Vec::new(),
            installed_mod_data_root: InstalledModDataRoot::ReinstallRequired,
        }
    }
}

impl LegacyDataPresence {
    pub(crate) fn without_game() -> Self {
        Self {
            game_path: None,
            roots: Vec::new(),
            installed_mod_data_root: InstalledModDataRoot::ReinstallRequired,
        }
    }
}

pub(crate) fn legacy_data_presence(game_path: &Path) -> LegacyDataPresence {
    LegacyDataPresence {
        game_path: Some(game_path.to_string_lossy().into_owned()),
        roots: present_legacy_roots(game_path),
        installed_mod_data_root: installed_mod_data_root(game_path),
    }
}

/// Measures the Legacy Roots in `game_path`. Blocking: it walks every file.
pub(crate) fn legacy_data_state(game_path: &Path) -> LegacyDataState {
    let presence = legacy_data_presence(game_path);
    LegacyDataState {
        game_path: presence.game_path,
        roots: presence
            .roots
            .into_iter()
            .map(|root| measure_root(root, &root.path_in(game_path)))
            .collect(),
        installed_mod_data_root: presence.installed_mod_data_root,
    }
}

fn present_legacy_roots(game_path: &Path) -> Vec<LegacyRoot> {
    LegacyRoot::ALL
        .into_iter()
        .filter(|root| is_real_directory(&root.path_in(game_path)))
        .collect()
}

pub(crate) fn is_real_directory(path: &Path) -> bool {
    std::fs::symlink_metadata(path).is_ok_and(|metadata| metadata.file_type().is_dir())
}

fn measure_root(name: LegacyRoot, root: &Path) -> LegacyDataRoot {
    let mut usage = LegacyDataRoot {
        name,
        size_bytes: 0,
        file_count: 0,
        hard_linked_file_count: 0,
        unreadable_entry_count: 0,
    };
    let mut pending = vec![root.to_path_buf()];
    while let Some(directory) = pending.pop() {
        let Ok(entries) = std::fs::read_dir(&directory) else {
            usage.unreadable_entry_count += 1;
            continue;
        };
        for entry in entries {
            let Ok(entry) = entry else {
                usage.unreadable_entry_count += 1;
                continue;
            };
            let path = entry.path();
            let Ok(metadata) = std::fs::symlink_metadata(&path) else {
                usage.unreadable_entry_count += 1;
                continue;
            };
            let file_type = metadata.file_type();
            if file_type.is_dir() {
                pending.push(path);
            } else if file_type.is_file() {
                usage.size_bytes += metadata.len();
                usage.file_count += 1;
                match link_count(&path, &metadata) {
                    Ok(links) if links > 1 => usage.hard_linked_file_count += 1,
                    Ok(_) => {}
                    Err(_) => usage.unreadable_entry_count += 1,
                }
            }
        }
    }
    usage
}

#[cfg(unix)]
fn link_count(_path: &Path, metadata: &Metadata) -> io::Result<u64> {
    use std::os::unix::fs::MetadataExt;
    Ok(metadata.nlink())
}

#[cfg(windows)]
fn link_count(path: &Path, _metadata: &Metadata) -> io::Result<u64> {
    use std::os::windows::fs::OpenOptionsExt;
    use std::os::windows::io::AsRawHandle;

    use windows::Win32::Foundation::HANDLE;
    use windows::Win32::Storage::FileSystem::{
        GetFileInformationByHandle, BY_HANDLE_FILE_INFORMATION,
    };

    // Access mode 0 queries metadata without read access, so a file the game
    // or another process holds open still reports its link count.
    let file = std::fs::OpenOptions::new().access_mode(0).open(path)?;
    let mut information = BY_HANDLE_FILE_INFORMATION::default();
    // SAFETY: `file` owns a valid handle for the duration of the call and
    // `information` is a writable struct of the expected layout.
    unsafe { GetFileInformationByHandle(HANDLE(file.as_raw_handle()), &raw mut information) }?;
    Ok(u64::from(information.nNumberOfLinks))
}

#[cfg(not(any(unix, windows)))]
fn link_count(_path: &Path, _metadata: &Metadata) -> io::Result<u64> {
    Ok(1)
}

pub(crate) fn installed_mod_data_root(game_path: &Path) -> InstalledModDataRoot {
    let named = std::fs::read(game_path.join(INSTALLED_HISTORY_DATABASE_CONTRACT))
        .ok()
        .and_then(|bytes| serde_json::from_slice::<serde_json::Value>(&bytes).ok())
        .and_then(|contract| {
            contract
                .get("dataRootDirectoryName")
                .and_then(serde_json::Value::as_str)
                .map(str::to_owned)
        });
    if named.as_deref() == Some(BAZAAR_DATA_DIRECTORY) {
        InstalledModDataRoot::Current
    } else {
        InstalledModDataRoot::ReinstallRequired
    }
}

pub(crate) async fn delete_legacy_root(
    maintenance: &DataMaintenanceLock,
    game_path: String,
    name: String,
) -> Result<DeleteLegacyRootResult, ActionError> {
    maintenance
        .run_blocking(move || {
            delete_legacy_root_blocking_with(Path::new(&game_path), &name, &SystemGameProcessProbe)
        })
        .await?
}

pub(crate) fn delete_legacy_root_blocking_with(
    game_path: &Path,
    name: &str,
    probe: &impl GameProcessProbe,
) -> Result<DeleteLegacyRootResult, ActionError> {
    let root = LegacyRoot::from_directory_name(name)
        .with_context(|| format!("{LEGACY_ROOT_ERR_UNKNOWN}:{name}"))?;
    ensure_valid_game_path(game_path)?;
    ensure_game_stopped_with(probe, game_path, GameStoppedOperation::LegacyDelete)?;

    let path = root.path_in(game_path);
    let removed = is_real_directory(&path);
    if removed {
        let report = remove_dir_with_retry(&path);
        if !report.is_empty() {
            return Err(ActionError::PartialFailure(report.failed));
        }
    }
    Ok(DeleteLegacyRootResult {
        removed,
        state: legacy_data_state(game_path),
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::problem::SemanticProblemCode;

    fn stopped(_: &Path) -> anyhow::Result<bool> {
        Ok(false)
    }

    fn valid_game_dir() -> tempfile::TempDir {
        let tmp = tempfile::tempdir().unwrap();
        #[cfg(target_os = "macos")]
        std::fs::create_dir_all(tmp.path().join("TheBazaar.app")).unwrap();
        #[cfg(target_os = "windows")]
        std::fs::write(tmp.path().join("TheBazaar.exe"), b"exe").unwrap();
        #[cfg(not(any(target_os = "macos", target_os = "windows")))]
        std::fs::write(tmp.path().join("TheBazaar"), b"exe").unwrap();
        tmp
    }

    fn write(path: &Path, bytes: &[u8]) {
        std::fs::create_dir_all(path.parent().unwrap()).unwrap();
        std::fs::write(path, bytes).unwrap();
    }

    fn seed_legacy_roots(game: &Path) {
        write(&game.join("BazaarPlusPlus/bazaarplusplus.db"), &[1; 13]);
        write(&game.join("BazaarPlusPlusV4/a/b/c.png"), &[4; 19]);
        write(&game.join("BazaarPlusPlusV4/d.txt"), &[4; 8]);
        write(&game.join("BazaarPlusPlusV5/bazaarplusplus.db"), &[5; 100]);
        write(&game.join("BazaarPlusPlusV5/Screenshots/run.png"), &[5; 20]);
        write(&game.join("BazaarPlusPlusV6/bazaarplusplus.db"), &[6; 210]);
        write(&game.join("BazaarPlusPlusV6/Screenshots/run.png"), &[6; 85]);
        write(
            &game.join("BazaarPlusPlusV6/CombatReplays/battle.mpack.gz"),
            &[6; 50],
        );
        write(
            &game.join(BAZAAR_DATA_DIRECTORY).join("bazaarplusplus.db"),
            &[7; 1000],
        );
    }

    #[test]
    fn the_legacy_root_list_never_names_the_current_data_root() {
        for root in LegacyRoot::ALL {
            assert_ne!(root.directory_name(), BAZAAR_DATA_DIRECTORY);
            assert_eq!(
                serde_json::to_value(root).unwrap(),
                serde_json::json!(root.directory_name())
            );
            assert_eq!(
                LegacyRoot::from_directory_name(root.directory_name()),
                Some(root)
            );
        }
        assert_eq!(LegacyRoot::from_directory_name(BAZAAR_DATA_DIRECTORY), None);
    }

    #[test]
    fn a_file_named_like_a_legacy_root_is_not_listed() {
        let game = tempfile::tempdir().unwrap();
        write(&game.path().join("BazaarPlusPlusV5"), b"file");

        assert!(legacy_data_state(game.path()).roots.is_empty());
    }

    #[cfg(unix)]
    #[test]
    fn measurement_does_not_follow_symbolic_links_and_counts_hard_links() {
        let game = tempfile::tempdir().unwrap();
        let outside = tempfile::tempdir().unwrap();
        write(&outside.path().join("big.bin"), &[0; 4096]);
        write(&game.path().join("BazaarPlusPlusV5/own.bin"), &[0; 5]);
        std::os::unix::fs::symlink(outside.path(), game.path().join("BazaarPlusPlusV5/outside"))
            .unwrap();
        std::fs::hard_link(
            game.path().join("BazaarPlusPlusV5/own.bin"),
            outside.path().join("linked.bin"),
        )
        .unwrap();
        std::os::unix::fs::symlink(outside.path(), game.path().join("BazaarPlusPlusV4")).unwrap();

        let state = legacy_data_state(game.path());

        assert_eq!(state.roots.len(), 1);
        let root = &state.roots[0];
        assert_eq!(root.name, LegacyRoot::V5);
        assert_eq!(root.size_bytes, 5);
        assert_eq!(root.file_count, 1);
        assert_eq!(root.hard_linked_file_count, 1);
    }

    #[test]
    fn installed_mod_data_root_requires_the_current_name_in_the_contract() {
        let game = tempfile::tempdir().unwrap();
        let contract = game.path().join(INSTALLED_HISTORY_DATABASE_CONTRACT);

        assert_eq!(
            installed_mod_data_root(game.path()),
            InstalledModDataRoot::ReinstallRequired
        );

        write(
            &contract,
            br#"{ "formatVersion": 1, "historyDatabaseUserVersion": 3 }"#,
        );
        assert_eq!(
            installed_mod_data_root(game.path()),
            InstalledModDataRoot::ReinstallRequired
        );

        write(
            &contract,
            br#"{ "formatVersion": 1, "dataRootDirectoryName": "BazaarPlusPlusV5" }"#,
        );
        assert_eq!(
            installed_mod_data_root(game.path()),
            InstalledModDataRoot::ReinstallRequired
        );

        write(
            &contract,
            br#"{ "formatVersion": 1, "dataRootDirectoryName": "BazaarPlusPlusV6" }"#,
        );
        assert_eq!(
            installed_mod_data_root(game.path()),
            InstalledModDataRoot::ReinstallRequired
        );

        write(&contract, br#"{ "dataRootDirectoryName": "#);
        assert_eq!(
            installed_mod_data_root(game.path()),
            InstalledModDataRoot::ReinstallRequired
        );

        let current = std::fs::read(
            Path::new(env!("CARGO_MANIFEST_DIR"))
                .join("../../bazaarplusplus-mod/src/BazaarPlusPlus.Storage/BazaarPlusPlus.history-database.json"),
        )
        .unwrap();
        write(&contract, &current);
        assert_eq!(
            installed_mod_data_root(game.path()),
            InstalledModDataRoot::Current
        );
    }

    #[test]
    fn deletes_only_the_confirmed_root_and_reports_an_absent_one() {
        let game = valid_game_dir();
        seed_legacy_roots(game.path());

        let result =
            delete_legacy_root_blocking_with(game.path(), "BazaarPlusPlusV4", &stopped).unwrap();

        assert!(result.removed);
        assert!(!game.path().join("BazaarPlusPlusV4").exists());
        assert!(game.path().join("BazaarPlusPlus").is_dir());
        assert!(game.path().join("BazaarPlusPlusV5").is_dir());
        assert!(game.path().join("BazaarPlusPlusV6").is_dir());
        assert!(game.path().join(BAZAAR_DATA_DIRECTORY).is_dir());
        assert_eq!(
            result
                .state
                .roots
                .iter()
                .map(|root| root.name)
                .collect::<Vec<_>>(),
            vec![LegacyRoot::Original, LegacyRoot::V5, LegacyRoot::V6]
        );

        let again =
            delete_legacy_root_blocking_with(game.path(), "BazaarPlusPlusV4", &stopped).unwrap();
        assert!(!again.removed);
    }

    #[test]
    fn a_name_outside_the_list_is_refused_and_nothing_changes() {
        let game = valid_game_dir();
        seed_legacy_roots(game.path());
        write(
            &game.path().join("BepInEx/plugins/BazaarPlusPlus.dll"),
            b"bpp",
        );

        for name in [
            BAZAAR_DATA_DIRECTORY,
            "BepInEx",
            "bazaarplusplusv5",
            "BazaarPlusPlusV5/Screenshots",
            "../BazaarPlusPlusV5",
            "",
        ] {
            let refused =
                delete_legacy_root_blocking_with(game.path(), name, &stopped).unwrap_err();
            let problem = refused.into_problem("delete_legacy_root");
            assert_eq!(problem.code, SemanticProblemCode::InstallActionFailed);
            assert_eq!(
                problem.params.get("operation").map(String::as_str),
                Some("delete_legacy_root")
            );
        }

        assert!(game
            .path()
            .join(BAZAAR_DATA_DIRECTORY)
            .join("bazaarplusplus.db")
            .is_file());
        assert!(game
            .path()
            .join("BepInEx/plugins/BazaarPlusPlus.dll")
            .is_file());
        assert!(game
            .path()
            .join("BazaarPlusPlusV5/Screenshots/run.png")
            .is_file());
        assert_eq!(legacy_data_state(game.path()).roots.len(), 4);
    }

    #[test]
    fn deletion_refuses_while_the_game_runs_or_cannot_be_inspected() {
        fn running(_: &Path) -> anyhow::Result<bool> {
            Ok(true)
        }
        fn unknown(_: &Path) -> anyhow::Result<bool> {
            Err(anyhow::anyhow!("cannot inspect processes"))
        }
        type Probe = fn(&Path) -> anyhow::Result<bool>;
        let probes: [Probe; 2] = [running, unknown];
        for refusing in probes {
            let game = valid_game_dir();
            seed_legacy_roots(game.path());

            let refused =
                delete_legacy_root_blocking_with(game.path(), "BazaarPlusPlusV5", &refusing)
                    .unwrap_err();

            assert_eq!(
                refused.into_problem("delete_legacy_root").code,
                SemanticProblemCode::LegacyDeleteBlockedByGame
            );
            assert!(game
                .path()
                .join("BazaarPlusPlusV5/bazaarplusplus.db")
                .is_file());
            assert!(game
                .path()
                .join("BazaarPlusPlusV5/Screenshots/run.png")
                .is_file());
        }
    }

    #[tokio::test]
    async fn reset_leaves_every_legacy_root_in_place() {
        let game = valid_game_dir();
        seed_legacy_roots(game.path());
        let v6_db_bytes = b"v6-sqlite-db-exact-bytes-0123456789abcdef";
        let v6_png_bytes = b"v6-screenshot-exact-bytes-png";
        let v6_replay_bytes = b"v6-combat-replay-exact-bytes-msgpack";
        write(
            &game.path().join("BazaarPlusPlusV6/bazaarplusplus.db"),
            v6_db_bytes,
        );
        write(
            &game.path().join("BazaarPlusPlusV6/Screenshots/run.png"),
            v6_png_bytes,
        );
        write(
            &game
                .path()
                .join("BazaarPlusPlusV6/CombatReplays/battle.mpack.gz"),
            v6_replay_bytes,
        );
        write(
            &game
                .path()
                .join("BazaarPlusPlusV7/Screenshots/2027-01-03/v7-run.png"),
            b"v7-screenshot-to-delete",
        );

        let expected_v7_root = crate::services::paths::bpp_data_dir(game.path());
        assert_eq!(expected_v7_root, game.path().join("BazaarPlusPlusV7"));

        let removed = crate::services::bepinex::reset_bpp_data_with(
            &DataMaintenanceLock::default(),
            &crate::stream::runtime::StreamRuntime::default(),
            game.path().to_string_lossy().into_owned(),
            expected_v7_root,
            stopped,
        )
        .await
        .unwrap();

        assert!(removed);
        assert!(!game.path().join("BazaarPlusPlusV7").exists());
        assert_eq!(
            std::fs::read(game.path().join("BazaarPlusPlusV6/bazaarplusplus.db")).unwrap(),
            v6_db_bytes
        );
        assert_eq!(
            std::fs::read(game.path().join("BazaarPlusPlusV6/Screenshots/run.png")).unwrap(),
            v6_png_bytes
        );
        assert_eq!(
            std::fs::read(
                game.path()
                    .join("BazaarPlusPlusV6/CombatReplays/battle.mpack.gz")
            )
            .unwrap(),
            v6_replay_bytes
        );
        let expected_v6_size =
            (v6_db_bytes.len() + v6_png_bytes.len() + v6_replay_bytes.len()) as u64;
        let state = legacy_data_state(game.path());
        assert_eq!(
            state
                .roots
                .iter()
                .map(|root| (root.name, root.size_bytes, root.file_count))
                .collect::<Vec<_>>(),
            vec![
                (LegacyRoot::Original, 13, 1),
                (LegacyRoot::V4, 27, 2),
                (LegacyRoot::V5, 120, 2),
                (LegacyRoot::V6, expected_v6_size, 3),
            ]
        );
    }

    #[test]
    fn listing_and_measuring_never_delete() {
        let game = valid_game_dir();
        seed_legacy_roots(game.path());
        for _ in 0..2 {
            let state = legacy_data_state(game.path());
            assert_eq!(state.roots.len(), 4);
        }
        for root in LegacyRoot::ALL {
            assert!(root.path_in(game.path()).is_dir());
        }
    }
}
