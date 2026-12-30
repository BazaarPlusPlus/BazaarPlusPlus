/// Root bypasses permission bits, so permission-denied tests must skip when run as root.
pub(crate) fn permission_bits_are_bypassed() -> bool {
    #[cfg(unix)]
    {
        // SAFETY: geteuid takes no arguments and cannot fail.
        unsafe { libc::geteuid() == 0 }
    }
    #[cfg(not(unix))]
    {
        false
    }
}

pub(crate) struct StoredPathInput {
    pub(crate) label: &'static str,
    pub(crate) raw: String,
}

/// Keep the drive-relative path on every platform because the stored-path rule is platform-independent.
pub(crate) fn stored_path_inputs(dir: &str, absolute: &std::path::Path) -> Vec<StoredPathInput> {
    [
        ("a/b.png", format!("{dir}/b.png")),
        (r"a\b.png", format!(r"{dir}\b.png")),
        ("a/../b.png", format!("{dir}/../b.png")),
        ("..", "..".to_string()),
        (".", ".".to_string()),
        ("empty", String::new()),
        ("blank", "   ".to_string()),
        ("absolute", absolute.to_string_lossy().into_owned()),
        ("UNC", r"\\server\share\b.png".to_string()),
        ("C:x.png", "C:x.png".to_string()),
    ]
    .into_iter()
    .map(|(label, raw)| StoredPathInput { label, raw })
    .collect()
}

pub(crate) fn write_stored_path_targets(
    root: &std::path::Path,
    dir: &str,
) -> Vec<(&'static str, std::path::PathBuf)> {
    [
        ("a/b.png", root.join(dir).join("b.png"), [200, 0, 0, 255]),
        ("b.png", root.join("b.png"), [0, 200, 0, 255]),
        (
            "server/share/b.png",
            root.join("server").join("share").join("b.png"),
            [0, 0, 200, 255],
        ),
    ]
    .into_iter()
    .map(|(label, path, color)| {
        std::fs::create_dir_all(path.parent().unwrap()).unwrap();
        crate::test_support::write_test_png(&path, color);
        (label, path)
    })
    .collect()
}

pub(crate) fn stored_path_target_of_pixel(pixel: [u8; 4]) -> &'static str {
    match pixel {
        [200, 0, 0, 255] => "a/b.png",
        [0, 200, 0, 255] => "b.png",
        [0, 0, 200, 255] => "server/share/b.png",
        other => panic!("no stored path target has the colour {other:?}"),
    }
}

pub(crate) fn describe_path_under(root: &std::path::Path, path: &std::path::Path) -> String {
    match path.strip_prefix(root) {
        Ok(rest) => std::iter::once("<root>".to_string())
            .chain(
                rest.components()
                    .map(|part| part.as_os_str().to_string_lossy().into_owned()),
            )
            .collect::<Vec<_>>()
            .join("/"),
        Err(_) => path.display().to_string(),
    }
}

pub(crate) fn assert_stored_path_table(
    caller: &str,
    inputs: &[StoredPathInput],
    expected: &[(&str, &str)],
    mut outcome: impl FnMut(&StoredPathInput) -> String,
) {
    let mut labels = inputs.iter().map(|input| input.label).collect::<Vec<_>>();
    let mut expected_labels = expected.iter().map(|(label, _)| *label).collect::<Vec<_>>();
    labels.sort_unstable();
    expected_labels.sort_unstable();
    assert_eq!(
        expected_labels, labels,
        "{caller}: the table must name every input once"
    );

    let mismatches = inputs
        .iter()
        .filter_map(|input| {
            let (_, want) = expected
                .iter()
                .find(|(label, _)| *label == input.label)
                .unwrap();
            if want.starts_with("pinned by ") {
                return None;
            }
            let got = outcome(input);
            (got != *want).then(|| format!("  {}: expected `{want}`, got `{got}`", input.label))
        })
        .collect::<Vec<_>>();
    assert!(
        mismatches.is_empty(),
        "{caller}:\n{}",
        mismatches.join("\n")
    );
}

pub(crate) fn rgba_png(width: u32, height: u32, pixels: &[u8]) -> Vec<u8> {
    let mut bytes = Vec::new();
    let mut encoder = png::Encoder::new(&mut bytes, width, height);
    encoder.set_color(png::ColorType::Rgba);
    encoder
        .write_header()
        .unwrap()
        .write_image_data(pixels)
        .unwrap();
    bytes
}

pub(crate) fn write_test_png(path: impl AsRef<std::path::Path>, color: [u8; 4]) {
    std::fs::write(path, rgba_png(64, 32, &color.repeat(64 * 32))).unwrap();
}

pub(crate) fn decode_png(bytes: &[u8]) -> (png::OutputInfo, Vec<u8>) {
    let mut reader = png::Decoder::new(std::io::Cursor::new(bytes))
        .read_info()
        .unwrap();
    let mut pixels = vec![0; reader.output_buffer_size().unwrap()];
    let info = reader.next_frame(&mut pixels).unwrap();
    assert_eq!(info.bit_depth, png::BitDepth::Eight);
    (info, pixels)
}

pub(crate) fn png_pixel(bytes: &[u8]) -> [u8; 4] {
    let (info, pixels) = decode_png(bytes);
    match info.color_type {
        png::ColorType::Rgb => [pixels[0], pixels[1], pixels[2], 255],
        png::ColorType::Rgba => pixels[..4].try_into().unwrap(),
        other => panic!("unexpected test image type {other:?}"),
    }
}
