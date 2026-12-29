use super::{staging::stage_export_inputs, GameInputs, PROGRESS, REVISION_FILE};
use anyhow::Context as _;
use std::ffi::OsString;
use std::io::{Read as _, Write as _};
use std::path::{Path, PathBuf};

#[derive(Clone)]
pub(crate) struct ExportArgs {
    pub data_dir: PathBuf,
    pub game_data: PathBuf,
    pub translations: PathBuf,
    pub out_dir: PathBuf,
    pub revision: String,
    pub catalog_hash: Option<String>,
    pub no_art_cache: bool,
    pub gamedata_etag: Option<String>,
    pub zh_etag: Option<String>,
}

impl ExportArgs {
    pub(crate) const CLI_OPTIONS: [&str; 9] = [
        "--data",
        "--game-data",
        "--translations",
        "--out",
        "--revision",
        "--gamedata-etag",
        "--zh-etag",
        "--catalog-hash",
        "--no-art-cache",
    ];

    pub(super) fn from_inputs(dir: &Path, inputs: &GameInputs, rebuild: bool) -> Self {
        Self {
            data_dir: inputs.data_dir.clone(),
            game_data: inputs.game_data.clone(),
            translations: inputs.translations.clone(),
            out_dir: dir.to_path_buf(),
            revision: inputs.revision.clone(),
            catalog_hash: Some(inputs.catalog_hash_hex.clone()),
            no_art_cache: rebuild,
            gamedata_etag: inputs.gamedata_etag.clone(),
            zh_etag: inputs.zh_etag.clone(),
        }
    }

    pub(crate) fn to_cli_args(&self) -> Vec<OsString> {
        let mut args: Vec<OsString> = vec![
            "card-catalog".into(),
            Self::CLI_OPTIONS[0].into(),
            self.data_dir.clone().into(),
            Self::CLI_OPTIONS[1].into(),
            self.game_data.clone().into(),
            Self::CLI_OPTIONS[2].into(),
            self.translations.clone().into(),
            Self::CLI_OPTIONS[3].into(),
            self.out_dir.clone().into(),
            Self::CLI_OPTIONS[4].into(),
            self.revision.clone().into(),
        ];
        for (option, value) in [
            (Self::CLI_OPTIONS[5], &self.gamedata_etag),
            (Self::CLI_OPTIONS[6], &self.zh_etag),
            (Self::CLI_OPTIONS[7], &self.catalog_hash),
        ] {
            if let Some(value) = value {
                args.extend([option.into(), value.into()]);
            }
        }
        if self.no_art_cache {
            args.push(Self::CLI_OPTIONS[8].into());
        }
        args
    }

    pub(crate) fn from_cli_values(values: [Option<OsString>; 9]) -> anyhow::Result<Self> {
        let [data, game_data, translations, out, revision, gamedata_etag, zh_etag, catalog_hash, no_art_cache] =
            values;
        let path = |value: Option<OsString>, option: &str| {
            value
                .map(PathBuf::from)
                .with_context(|| format!("card-catalog requires {option}"))
        };
        let text = |value: Option<OsString>| value.map(|v| v.to_string_lossy().into_owned());
        Ok(Self {
            data_dir: path(data, Self::CLI_OPTIONS[0])?,
            game_data: path(game_data, Self::CLI_OPTIONS[1])?,
            translations: path(translations, Self::CLI_OPTIONS[2])?,
            out_dir: path(out, Self::CLI_OPTIONS[3])?,
            revision: text(revision)
                .with_context(|| format!("card-catalog requires {}", Self::CLI_OPTIONS[4]))?,
            gamedata_etag: text(gamedata_etag),
            zh_etag: text(zh_etag),
            catalog_hash: text(catalog_hash),
            no_art_cache: no_art_cache.is_some(),
        })
    }
}

/// `bppinstaller card-catalog`: one export, run by the installer as its own child process.
/// It reports `progress <done> <total>` lines on stdout.
pub(crate) fn export(args: &ExportArgs) -> anyhow::Result<()> {
    std::thread::spawn(|| {
        let _ = std::io::stdin().read_to_end(&mut Vec::new());
        std::process::exit(2);
    });
    #[cfg(unix)]
    // SAFETY: setpriority only changes this process's scheduling priority.
    unsafe {
        libc::setpriority(libc::PRIO_PROCESS, 0, 10);
    }
    // The game replaces these files when it updates; the export reads copies.
    let staged = stage_export_inputs(args)?;
    let previous = args.out_dir.join("index.json");
    let reported = std::cell::Cell::new(usize::MAX);
    let report = |done: usize, total: usize| {
        let percent = done * 100 / total.max(1);
        if reported.replace(percent) != percent {
            let mut stdout = std::io::stdout().lock();
            let _ = writeln!(stdout, "{PROGRESS}{done} {total}");
            let _ = stdout.flush();
        }
    };
    let summary = card_catalog::extract(&card_catalog::Inputs {
        data_dir: &args.data_dir,
        game_data: &staged.game_data,
        translations: &staged.translations,
        previous: previous.is_file().then_some(previous.as_path()),
        out_dir: &args.out_dir,
        buildid: None,
        gamedata_etag: args.gamedata_etag.clone(),
        zh_etag: args.zh_etag.clone(),
        publication: false,
        art_cache: args
            .catalog_hash
            .as_deref()
            .map(|catalog_hash| card_catalog::ArtCacheOptions {
                export_format: super::EXPORT_FORMAT,
                catalog_hash,
                use_existing_cache: !args.no_art_cache,
            }),
        require_fx: false,
        progress: Some(&report),
        threads: std::thread::available_parallelism().map_or(1, |n| (n.get() / 2).clamp(1, 4)),
    })?;
    prune_locale_files(&args.out_dir, "text-", &summary.text)?;
    prune_locale_files(&args.out_dir, "encounters-", &summary.encounter_files)?;
    std::fs::write(args.out_dir.join(REVISION_FILE), &args.revision)?;
    Ok(())
}

/// Locale JSON files are replaced on every game update; keep only the current ones.
fn prune_locale_files(
    out_dir: &Path,
    prefix: &str,
    files: &std::collections::BTreeMap<String, String>,
) -> anyhow::Result<()> {
    let keep: Vec<&str> = files.values().map(String::as_str).collect();
    for entry in std::fs::read_dir(out_dir)? {
        let name = entry?.file_name();
        let name = name.to_string_lossy();
        if name.starts_with(prefix) && !keep.contains(&name.as_ref()) {
            std::fs::remove_file(out_dir.join(name.as_ref()))?;
        }
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn cli_preserves_paths_and_omits_absent_etags() {
        let args = ExportArgs::from_cli_values([
            Some("Game Data".into()),
            Some("GameData.db".into()),
            Some("zh-CN.bytes".into()),
            Some("catalog".into()),
            Some("rev".into()),
            None,
            Some("translation".into()),
            None,
            None,
        ])
        .unwrap();
        assert_eq!(
            args.to_cli_args(),
            [
                "card-catalog",
                "--data",
                "Game Data",
                "--game-data",
                "GameData.db",
                "--translations",
                "zh-CN.bytes",
                "--out",
                "catalog",
                "--revision",
                "rev",
                "--zh-etag",
                "translation",
            ]
        );
    }

    #[test]
    fn pruning_keeps_the_card_text_the_index_names() {
        let dir = tempfile::tempdir().unwrap();
        let old = "text-zh-00000000000000000000.json";
        let kept = [
            "text-en-11111111111111111111.json",
            "text-zh-22222222222222222222.json",
        ];
        for name in [old, kept[0], kept[1], "0123456789abcdef0123.webp"] {
            std::fs::write(dir.path().join(name), "").unwrap();
        }
        let text = std::collections::BTreeMap::from([
            ("en".to_owned(), kept[0].to_owned()),
            ("zh".to_owned(), kept[1].to_owned()),
        ]);
        prune_locale_files(dir.path(), "text-", &text).unwrap();
        assert!(!dir.path().join(old).exists());
        for name in [kept[0], kept[1], "0123456789abcdef0123.webp"] {
            assert!(dir.path().join(name).exists(), "{name}");
        }
        let old_enc = "encounters-zh-00000000000000000000.json";
        let kept_enc = "encounters-zh-33333333333333333333.json";
        for name in [old_enc, kept_enc] {
            std::fs::write(dir.path().join(name), "").unwrap();
        }
        let encounters = std::collections::BTreeMap::from([("zh".to_owned(), kept_enc.to_owned())]);
        prune_locale_files(dir.path(), "encounters-", &encounters).unwrap();
        assert!(!dir.path().join(old_enc).exists());
        assert!(dir.path().join(kept_enc).exists());
        assert_eq!(
            card_catalog::catalog_mime(kept_enc),
            Some("application/json")
        );
    }
}
