use anyhow::{anyhow, bail, Context as _};
#[cfg(any(target_os = "windows", test))]
use std::ffi::OsStr;
use std::ffi::OsString;
use std::io::Write;
use std::path::{Path, PathBuf};

#[cfg(any(target_os = "windows", test))]
pub(crate) const TOAST_ACTIVATED_ARG: &str = "--ghost-toast-activated";

/// Returns true when the command-line arguments after argv[0] represent a Windows COM
/// `LocalServer32` toast activation launch (`--ghost-toast-activated`, optionally followed by
/// a single COM `-Embedding` / `/Embedding` switch).
#[cfg(any(target_os = "windows", test))]
pub(crate) fn is_toast_activation_args<S: AsRef<OsStr>>(args: &[S]) -> bool {
    let Some((first, rest)) = args.split_first() else {
        return false;
    };
    if first.as_ref() != OsStr::new(TOAST_ACTIVATED_ARG) {
        return false;
    }
    match rest {
        [] => true,
        [only] => only.as_ref().to_str().is_some_and(|s| {
            s.eq_ignore_ascii_case("-Embedding") || s.eq_ignore_ascii_case("/Embedding")
        }),
        _ => false,
    }
}

const HELP: &str = "Usage:\n  bppinstaller repair --game <directory> [--stub <file>] [--manifest <file>]\n  bppinstaller card-catalog --data <directory> --game-data <file> --translations <file> --out <directory> --revision <id> [--gamedata-etag <etag>] [--zh-etag <etag>] [--catalog-hash <hex>] [--no-art-cache]\n\nrepair: Repair the macOS launch trampoline of an existing BepInEx installation.\nKeeps the installed Payload and user data. With --manifest, writes a sorted\npath/sha256 manifest outside the game directory. Packaged apps use their bundled\nstub; source checkouts must supply --stub.\n\ncard-catalog: Export the card catalog History shows from the installed game.\nWith --catalog-hash, cache art locally. --no-art-cache rebuilds it from bundles.\nThe desktop app runs it as a child process and stops it by closing stdin.\n\nWithout arguments, starts the desktop app.";

pub fn run(arguments: impl IntoIterator<Item = OsString>) -> Option<i32> {
    let collected: Vec<OsString> = arguments.into_iter().collect();
    #[cfg(target_os = "windows")]
    if is_toast_activation_args(&collected) {
        return None;
    }
    let mut args = collected.into_iter();
    let command = args.next()?;
    if command == "--help" || command == "-h" {
        println!("{HELP}");
        return Some(0);
    }
    let result = if command == "repair" {
        repair(args)
    } else if command == "card-catalog" {
        card_catalog(args)
    } else {
        Err(anyhow!(
            "Unknown command: {}\n{HELP}",
            command.to_string_lossy()
        ))
    };
    Some(match result {
        Ok(()) => 0,
        Err(error) => {
            eprintln!("{error:#}");
            1
        }
    })
}

fn options<const N: usize>(
    command: &str,
    names: [&str; N],
    mut args: impl Iterator<Item = OsString>,
) -> anyhow::Result<[Option<OsString>; N]> {
    let mut values: [Option<OsString>; N] = std::array::from_fn(|_| None);
    while let Some(option) = args.next() {
        let Some(index) = names.iter().position(|name| option == *name) else {
            bail!("Unknown {command} option: {}", option.to_string_lossy());
        };
        if values[index].is_some() {
            bail!("Duplicate option: {}", option.to_string_lossy());
        }
        if option == "--no-art-cache" {
            values[index] = Some(option);
            continue;
        }
        values[index] = Some(
            args.next()
                .with_context(|| format!("Missing value for {}", option.to_string_lossy()))?,
        );
    }
    Ok(values)
}

fn canonical_game(game: Option<OsString>, command: &str) -> anyhow::Result<PathBuf> {
    PathBuf::from(game.with_context(|| format!("{command} requires --game <directory>"))?)
        .canonicalize()
        .context("Cannot open game directory")
}

/// Stage next to the destination so publishing can use an atomic rename.
fn stage_manifest(
    path: PathBuf,
    game: &Path,
) -> anyhow::Result<(tempfile::NamedTempFile, PathBuf)> {
    let parent = path
        .parent()
        .filter(|parent| !parent.as_os_str().is_empty())
        .unwrap_or(Path::new("."));
    let parent = parent
        .canonicalize()
        .context("Cannot open manifest directory")?;
    if parent.starts_with(game) {
        bail!("Write the manifest outside the game directory");
    }
    match std::fs::symlink_metadata(&path) {
        Ok(metadata) if !metadata.file_type().is_file() => {
            bail!("Manifest destination must be a regular file");
        }
        Err(error) if error.kind() != std::io::ErrorKind::NotFound => {
            bail!("Cannot inspect manifest destination: {error}");
        }
        _ => {}
    }
    let file = tempfile::NamedTempFile::new_in(parent).context("Cannot stage manifest")?;
    Ok((file, path))
}

fn publish_manifest(
    (mut file, path): (tempfile::NamedTempFile, PathBuf),
    output: &str,
) -> anyhow::Result<()> {
    file.write_all(output.as_bytes())
        .context("Cannot write manifest")?;
    file.persist(path).context("Cannot publish manifest")?;
    Ok(())
}

fn repair(args: impl Iterator<Item = OsString>) -> anyhow::Result<()> {
    let [game, stub, manifest] = options("repair", ["--game", "--stub", "--manifest"], args)?;
    let game = canonical_game(game, "repair")?;
    let stub = match stub {
        Some(path) => PathBuf::from(path),
        None => std::env::current_exe()?
            .parent()
            .context("Cannot locate installer executable directory")?
            .join("../Resources/Trampoline/bpp_launcher"),
    };
    let manifest = manifest
        .map(|path| stage_manifest(PathBuf::from(path), &game))
        .transpose()?;
    crate::services::bepinex::repair_deployed_game(&game, &stub)?;
    match manifest {
        Some(staged) => {
            let entries = crate::services::file_manifest::tree_manifest(&game)?;
            publish_manifest(staged, &crate::services::file_manifest::json(&entries)?)
        }
        None => {
            println!("Repaired {}", game.display());
            Ok(())
        }
    }
}

fn card_catalog(args: impl Iterator<Item = OsString>) -> anyhow::Result<()> {
    let values = options(
        "card-catalog",
        crate::card_catalog::ExportArgs::CLI_OPTIONS,
        args,
    )?;
    let export_args = crate::card_catalog::ExportArgs::from_cli_values(values)?;
    crate::card_catalog::export(&export_args)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::card_catalog::ExportArgs;

    #[test]
    fn catalog_cache_options_round_trip_with_a_valueless_rebuild_flag() {
        let parse = |args: Vec<OsString>| {
            let values = options("card-catalog", ExportArgs::CLI_OPTIONS, args.into_iter())?;
            ExportArgs::from_cli_values(values)
        };
        let args = parse(
            [
                "--data",
                "Data",
                "--game-data",
                "db",
                "--translations",
                "zh",
                "--out",
                "out",
                "--no-art-cache",
                "--revision",
                "rev",
                "--catalog-hash",
                "abc",
            ]
            .into_iter()
            .map(OsString::from)
            .collect(),
        )
        .unwrap();
        let mut cli = args.to_cli_args();
        cli.remove(0);
        let parsed = parse(cli.clone()).unwrap();
        assert_eq!(parsed.catalog_hash.as_deref(), Some("abc"));
        assert!(parsed.no_art_cache);
        cli.push("--no-art-cache".into());
        assert!(parse(cli).is_err());
        for option in ExportArgs::CLI_OPTIONS {
            assert!(HELP.contains(option));
        }
    }

    #[test]
    fn toast_activation_args_fall_through_on_windows_and_reject_unexpected_flags() {
        assert!(is_toast_activation_args(&[TOAST_ACTIVATED_ARG]));
        assert!(is_toast_activation_args(&[
            TOAST_ACTIVATED_ARG,
            "-Embedding"
        ]));
        assert!(is_toast_activation_args(&[
            TOAST_ACTIVATED_ARG,
            "/embedding"
        ]));
        assert!(!is_toast_activation_args(&[] as &[&str]));
        assert!(!is_toast_activation_args(&["-Embedding"]));
        assert!(!is_toast_activation_args(&[
            TOAST_ACTIVATED_ARG,
            "-Embedding",
            "-Embedding"
        ]));
        assert!(!is_toast_activation_args(&[
            TOAST_ACTIVATED_ARG,
            "--unexpected"
        ]));

        #[cfg(target_os = "windows")]
        {
            assert_eq!(run([OsString::from(TOAST_ACTIVATED_ARG)]), None);
            assert_eq!(
                run([
                    OsString::from(TOAST_ACTIVATED_ARG),
                    OsString::from("-Embedding")
                ]),
                None
            );
            assert_eq!(
                run([
                    OsString::from(TOAST_ACTIVATED_ARG),
                    OsString::from("-Embedding"),
                    OsString::from("-Embedding")
                ]),
                Some(1)
            );
        }
        #[cfg(not(target_os = "windows"))]
        {
            assert_eq!(run([OsString::from(TOAST_ACTIVATED_ARG)]), Some(1));
        }
        assert_eq!(
            run([
                OsString::from(TOAST_ACTIVATED_ARG),
                OsString::from("--unexpected")
            ]),
            Some(1)
        );
    }
}
