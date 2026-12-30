use windows::core::PCWSTR;
use windows::Win32::System::Registry::{
    RegCloseKey, RegOpenKeyExW, RegQueryValueExW, HKEY, REG_EXPAND_SZ, REG_SAM_FLAGS, REG_SZ,
    REG_VALUE_TYPE,
};

pub(super) fn read_string(
    root: HKEY,
    path: &str,
    name: &str,
    access: REG_SAM_FLAGS,
) -> Option<String> {
    let wide = |s: &str| s.encode_utf16().chain([0]).collect::<Vec<_>>();
    let path = wide(path);
    let name = wide(name);
    let mut key = HKEY::default();
    let mut kind = REG_VALUE_TYPE::default();
    // Windows paths are limited to 32K UTF-16 code units.
    let mut buffer = vec![0u16; 32768];
    let mut bytes = (buffer.len() * 2) as u32;
    // SAFETY: Both names are NUL-terminated. The output buffer holds the advertised
    // byte count, and the opened key is closed even if the query fails.
    unsafe {
        RegOpenKeyExW(root, PCWSTR(path.as_ptr()), None, access, &mut key)
            .ok()
            .ok()?;
        let result = RegQueryValueExW(
            key,
            PCWSTR(name.as_ptr()),
            None,
            Some(&mut kind),
            Some(buffer.as_mut_ptr().cast()),
            Some(&mut bytes),
        );
        let _ = RegCloseKey(key);
        result.ok().ok()?;
    }
    if !matches!(kind, REG_SZ | REG_EXPAND_SZ) || !bytes.is_multiple_of(2) {
        return None;
    }
    let value = &buffer[..bytes as usize / 2];
    String::from_utf16(value.strip_suffix(&[0]).unwrap_or(value)).ok()
}
