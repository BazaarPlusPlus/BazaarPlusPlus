mod build_support;

use std::path::Path;
use std::process::Command;

fn main() {
    generate_badges().expect("generate embedded badge lookup");
    compile_macos_trampoline_stub();
    tauri_build::build();
}

/// The stub must exist before `tauri_build` validates the configured resources.
fn compile_macos_trampoline_stub() {
    if std::env::var("CARGO_CFG_TARGET_OS").as_deref() != Ok("macos") {
        return;
    }

    let source = "trampoline/bpp_launcher.c";
    let output = "resources/Trampoline/macos/bpp_launcher";
    // Rewriting an unchanged watched output makes Cargo mark the package dirty on the next command.
    println!("cargo:rerun-if-changed={source}");
    println!("cargo:rerun-if-changed={output}");

    let source_modified = std::fs::metadata(source)
        .and_then(|metadata| metadata.modified())
        .unwrap_or_else(|err| panic!("cannot inspect trampoline source {source}: {err}"));
    let output_modified = match std::fs::metadata(output) {
        Ok(metadata) => Some(
            metadata
                .modified()
                .unwrap_or_else(|err| panic!("cannot inspect trampoline output {output}: {err}")),
        ),
        Err(err) if err.kind() == std::io::ErrorKind::NotFound => None,
        Err(err) => panic!("cannot inspect trampoline output {output}: {err}"),
    };

    if !build_support::should_compile_trampoline(source_modified, output_modified)
        && has_required_macos_deployment_target(output)
    {
        return;
    }

    if let Some(parent) = Path::new(output).parent() {
        std::fs::create_dir_all(parent)
            .unwrap_or_else(|err| panic!("cannot create {}: {err}", parent.display()));
    }

    let deployment_target_arg = format!(
        "-mmacosx-version-min={}",
        build_support::MACOS_TRAMPOLINE_DEPLOYMENT_TARGET
    );
    let status = Command::new("clang")
        .args([
            "-arch",
            "arm64",
            deployment_target_arg.as_str(),
            "-O2",
            "-o",
            output,
            source,
        ])
        .status()
        .unwrap_or_else(|err| panic!("failed to run clang for trampoline stub: {err}"));
    if !status.success() {
        panic!("clang failed to compile the macOS trampoline stub ({source})");
    }

    if !has_required_macos_deployment_target(output) {
        panic!(
            "macOS trampoline stub has no {} deployment target: {output}",
            build_support::MACOS_TRAMPOLINE_DEPLOYMENT_TARGET
        );
    }
}

fn has_required_macos_deployment_target(output: &str) -> bool {
    let otool_output = Command::new("otool")
        .args(["-l", output])
        .output()
        .unwrap_or_else(|err| panic!("failed to run otool for trampoline stub: {err}"));
    if !otool_output.status.success() {
        panic!(
            "otool failed to inspect the macOS trampoline stub ({output}): {}",
            String::from_utf8_lossy(&otool_output.stderr).trim()
        );
    }

    build_support::has_macos_trampoline_deployment_target(
        &String::from_utf8_lossy(&otool_output.stdout),
        build_support::MACOS_TRAMPOLINE_DEPLOYMENT_TARGET,
    )
}

fn generate_badges() -> std::io::Result<()> {
    fn collect(dir: &Path, files: &mut Vec<std::path::PathBuf>) -> std::io::Result<()> {
        println!("cargo:rerun-if-changed={}", dir.display());
        for entry in std::fs::read_dir(dir)? {
            let path = entry?.path();
            if path.is_dir() {
                collect(&path, files)?;
            } else {
                files.push(path);
            }
        }
        Ok(())
    }

    let root = Path::new("resources/stream/badges");
    let mut files = Vec::new();
    collect(root, &mut files)?;
    files.sort();
    let mut code =
        String::from("fn lookup_badge(path: &str) -> Option<&'static [u8]> { match path {\n");
    for file in files {
        println!("cargo:rerun-if-changed={}", file.display());
        let key = file
            .strip_prefix(root)
            .expect("badge under root")
            .to_string_lossy()
            .replace('\\', "/");
        code.push_str(&format!(
            "{key:?} => Some(include_bytes!({:?})),\n",
            std::env::current_dir()?.join(file)
        ));
    }
    code.push_str("_ => None, } }");
    let out = std::env::var_os("OUT_DIR").expect("Cargo build directory");
    std::fs::write(Path::new(&out).join("badges.rs"), code)
}
