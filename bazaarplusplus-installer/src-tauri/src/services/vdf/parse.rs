use anyhow::bail;
pub(crate) const THE_BAZAAR_APP_ID: &str = "1617400";
pub(crate) const LAUNCH_OPTIONS_KEY: &str = "LaunchOptions";
pub(crate) fn launch_options_empty_in_content(vdf_content: &str) -> anyhow::Result<Option<bool>> {
    let lines = vdf_content.lines().collect::<Vec<_>>();
    let Some((apps_open, apps_close)) = find_apps_block(&lines) else {
        bail!("Malformed VDF: could not locate Steam/apps object");
    };
    let Some((app_open, app_close)) =
        find_named_block(&lines, apps_open + 1..apps_close, THE_BAZAAR_APP_ID)
    else {
        return Ok(None);
    };

    let mut nested_depth = 0usize;
    for &line in &lines[app_open + 1..app_close] {
        match line.trim() {
            "{" => {
                nested_depth += 1;
                continue;
            }
            "}" => {
                nested_depth = nested_depth.saturating_sub(1);
                continue;
            }
            _ => {}
        }
        if nested_depth == 0
            && parse_line_pair(line).is_some_and(|(key, value)| {
                key.eq_ignore_ascii_case(LAUNCH_OPTIONS_KEY) && !value.is_empty()
            })
        {
            return Ok(Some(false));
        }
    }
    Ok(Some(true))
}

fn parse_line_pair(line: &str) -> Option<(&str, &str)> {
    let trimmed = &line[line.find('"')?..];

    let (key, rest) = parse_quoted(trimmed)?;
    let rest = rest.trim_start();
    let (value, remainder) = parse_quoted(rest)?;
    if !remainder.trim().is_empty() {
        return None;
    }

    Some((key, value))
}

fn find_apps_block(lines: &[&str]) -> Option<(usize, usize)> {
    let mut range = 0..lines.len();
    for key in ["UserLocalConfigStore", "Software", "Valve", "Steam"] {
        let (open, close) = find_named_block(lines, range, key)?;
        range = open + 1..close;
    }
    find_named_block(lines, range, "apps")
}

/// Search only direct children of the enclosing object's interior.
fn find_named_block(
    lines: &[&str],
    range: std::ops::Range<usize>,
    key: &str,
) -> Option<(usize, usize)> {
    let needle = format!("\"{key}\"");
    let mut depth = 0usize;
    let mut named = false;
    let mut open = None;
    for idx in range {
        match lines[idx].trim() {
            "" => {}
            line if line.starts_with("//") => {}
            "{" => {
                if depth == 0 && named {
                    open = Some(idx);
                }
                depth += 1;
                named = false;
            }
            "}" => {
                depth = depth.checked_sub(1)?;
                if depth == 0 {
                    if let Some(start) = open {
                        return Some((start, idx));
                    }
                }
            }
            line if depth == 0 => named = line.eq_ignore_ascii_case(&needle),
            _ => {}
        }
    }
    None
}

pub fn clear_launch_options(vdf_content: &str) -> anyhow::Result<Option<String>> {
    let lines = vdf_content.lines().collect::<Vec<_>>();
    let Some((apps_open, apps_close)) = find_apps_block(&lines) else {
        bail!("Malformed VDF: could not locate Steam/apps object");
    };
    let Some((app_open, app_close)) =
        find_named_block(&lines, apps_open + 1..apps_close, THE_BAZAAR_APP_ID)
    else {
        return Ok(None);
    };

    let mut nested_depth = 0usize;
    let mut launch_option_lines = Vec::new();
    for (idx, &line) in lines.iter().enumerate().take(app_close).skip(app_open + 1) {
        match line.trim() {
            "{" => {
                nested_depth += 1;
                continue;
            }
            "}" => {
                nested_depth = nested_depth.saturating_sub(1);
                continue;
            }
            _ => {}
        }
        if nested_depth == 0
            && parse_line_pair(line)
                .is_some_and(|(key, _value)| key.eq_ignore_ascii_case(LAUNCH_OPTIONS_KEY))
        {
            launch_option_lines.push(idx);
        }
    }
    if launch_option_lines.is_empty() {
        return Ok(None);
    }
    Ok(Some(
        lines
            .iter()
            .enumerate()
            .filter(|(idx, _)| !launch_option_lines.contains(idx))
            .map(|(_, &line)| line)
            .collect::<Vec<_>>()
            .join("\n"),
    ))
}

fn parse_quoted(input: &str) -> Option<(&str, &str)> {
    input.strip_prefix('"')?;
    let mut escaped = false;
    let mut end = None;
    let chars = input.char_indices();

    for (idx, ch) in chars.skip(1) {
        if escaped {
            escaped = false;
            continue;
        }

        if ch == '\\' {
            escaped = true;
            continue;
        }

        if ch == '"' {
            end = Some(idx);
            break;
        }
    }

    let end = end?;
    Some((&input[1..end], &input[end + 1..]))
}

pub(crate) fn parse_library_folders(mut input: &str, app_id: &str) -> Option<Vec<(String, bool)>> {
    fn skip(mut input: &str) -> &str {
        loop {
            input = input.trim_start();
            if !input.starts_with("//") {
                return input;
            }
            input = input.split_once('\n').map_or("", |(_, rest)| rest);
        }
    }

    let mut blocks = Vec::new();
    let mut folders = Vec::new();
    let mut path = None;
    let mut installed = false;
    loop {
        input = skip(input);
        if input.is_empty() {
            return (blocks.is_empty() && !folders.is_empty()).then_some(folders);
        }
        if let Some(rest) = input.strip_prefix('}') {
            blocks.pop()?;
            if blocks.len() == 1 {
                if let Some(path) = path.take() {
                    folders.push((path, installed));
                }
                installed = false;
            }
            input = rest;
            continue;
        }
        let (key, rest) = parse_quoted(input)?;
        let rest = skip(rest);
        if let Some(rest) = rest.strip_prefix('{') {
            blocks.push(key);
            input = rest;
            continue;
        }
        let (value, rest) = parse_quoted(rest)?;
        match blocks.as_slice() {
            [_, _] if key == "path" => {
                path = Some(value.replace(r"\\", r"\").replace(r#"\""#, "\""))
            }
            [_, _, "apps"] if key == app_id => installed = true,
            _ => {}
        }
        input = rest;
    }
}

#[test]
fn libraries_ignore_comments_and_unrelated_nested_keys() {
    let input = r#""libraryfolders" { "0" {
        "path" "D:\\Games" // "apps" { "42" "1" }
        "label" "a \"quoted\" label"
        "other" { "path" "wrong" "apps" { "42" "1" } }
    } }"#;
    assert_eq!(
        parse_library_folders(input, "42"),
        Some(vec![(r"D:\Games".into(), false)])
    );
    assert_eq!(
        parse_library_folders(input.trim_end_matches('}'), "42"),
        None
    );
}

#[test]
fn path_unescapes_quotes_without_consuming_windows_separators() {
    assert_eq!(
        parse_library_folders(
            r#""libraryfolders" { "0" { "path" "C:\Steam\"Beta\"" } }"#,
            "42"
        ),
        Some(vec![(r#"C:\Steam"Beta""#.into(), false)])
    );
}
