// A UnityFS v6 archive with tail block info. The v22 AssetBundle points to
// an external v23 Texture2D. All type and field names use local strings.
type Field = (u8, &'static str, &'static str);

fn serialized(
    version: u32,
    class: i32,
    fields: &[Field],
    body: &[u8],
    external: Option<&str>,
) -> Vec<u8> {
    let mut meta = b"6000.0.0f1\0".to_vec();
    meta.extend(19i32.to_le_bytes()); // StandaloneWindows64
    meta.push(1); // type trees enabled
    meta.extend(1i32.to_le_bytes());
    meta.extend(class.to_le_bytes());
    meta.extend([0, 255, 255]); // not stripped, no script
    meta.extend([0; 16]);
    if version >= 23 {
        meta.extend([0; 16]);
        meta.extend(1i32.to_le_bytes());
        meta.extend(b"mhtt");
        meta.extend(1i32.to_le_bytes());
    }
    let mut nodes = Vec::new();
    let mut strings = Vec::new();
    for (index, &(level, ty, name)) in fields.iter().enumerate() {
        nodes.extend([1, 0, level, u8::from(ty == "Array")]);
        for label in [ty, name] {
            nodes.extend((strings.len() as u32).to_le_bytes());
            strings.extend(label.as_bytes());
            strings.push(0);
        }
        let size: i32 = match ty {
            "int" => 4,
            "SInt64" => 8,
            _ => -1,
        };
        nodes.extend(size.to_le_bytes());
        nodes.extend((index as u32).to_le_bytes());
        let flags: u32 = if ty == "string" { 0x4000 } else { 0 };
        nodes.extend(flags.to_le_bytes());
        nodes.extend([0; 8]);
    }
    meta.extend((fields.len() as u32).to_le_bytes());
    meta.extend((strings.len() as u32).to_le_bytes());
    meta.extend(nodes);
    meta.extend(strings);
    meta.extend(0i32.to_le_bytes()); // type dependencies
    meta.extend(1i32.to_le_bytes()); // one object
    meta.resize(meta.len().next_multiple_of(4), 0);
    meta.extend(i64::from(class).to_le_bytes()); // use class as path ID
    meta.extend(0i64.to_le_bytes());
    meta.extend((body.len() as u32).to_le_bytes());
    meta.extend(0i32.to_le_bytes()); // type index
    meta.extend(0i32.to_le_bytes()); // scripts
    meta.extend(i32::from(external.is_some()).to_le_bytes());
    if let Some(path) = external {
        meta.extend([0; 21]); // empty name, GUID and type
        meta.extend(path.as_bytes());
        meta.push(0);
    }
    meta.extend([0; 5]); // ref types and user information
    let start = (48 + meta.len()).next_multiple_of(16);
    let mut file = vec![0; 48];
    file[8..12].copy_from_slice(&version.to_be_bytes());
    file[20..24].copy_from_slice(&(meta.len() as u32).to_be_bytes());
    file[24..32].copy_from_slice(&((start + body.len()) as u64).to_be_bytes());
    file[32..40].copy_from_slice(&(start as u64).to_be_bytes());
    file.extend(meta);
    file.resize(start, 0);
    file.extend(body);
    file
}

pub fn bundle() -> Vec<u8> {
    let path = "assets/星.png";
    let mut entry = 1i32.to_le_bytes().to_vec();
    entry.extend((path.len() as u32).to_le_bytes());
    entry.extend(path.as_bytes());
    entry.resize(entry.len().next_multiple_of(4), 0);
    entry.extend(1i32.to_le_bytes());
    entry.extend(28i64.to_le_bytes());
    let container = serialized(
        22,
        142,
        &[
            (0, "AssetBundle", "Base"),
            (1, "map", "m_Container"),
            (2, "Array", "Array"),
            (3, "int", "size"),
            (3, "pair", "data"),
            (4, "string", "first"),
            (4, "AssetInfo", "second"),
            (5, "PPtr<Object>", "asset"),
            (6, "int", "m_FileID"),
            (6, "SInt64", "m_PathID"),
        ],
        &entry,
        Some("archive:/CAB/texture"),
    );
    let mut pixels: Vec<_> = [1i32, 2, 4, 8]
        .into_iter()
        .flat_map(i32::to_le_bytes)
        .collect();
    pixels.extend([0, 0, 0, 255, 255, 255, 255, 128]);
    let texture = serialized(
        23,
        28,
        &[
            (0, "Texture2D", "Base"),
            (1, "int", "m_Width"),
            (1, "int", "m_Height"),
            (1, "int", "m_TextureFormat"),
            (1, "TypelessData", "image data"),
        ],
        &pixels,
        None,
    );
    let size = (container.len() + texture.len()) as u32;
    let mut info = vec![0; 16];
    info.extend(1u32.to_be_bytes());
    info.extend(size.to_be_bytes());
    info.extend(size.to_be_bytes());
    info.extend(0u16.to_be_bytes());
    info.extend(2u32.to_be_bytes());
    for (name, offset, len) in [
        ("main", 0, container.len()),
        ("texture", container.len(), texture.len()),
    ] {
        info.extend((offset as u64).to_be_bytes());
        info.extend((len as u64).to_be_bytes());
        info.extend(4u32.to_be_bytes());
        info.extend(name.as_bytes());
        info.push(0);
    }
    let mut bytes = b"UnityFS\0".to_vec();
    bytes.extend(6u32.to_be_bytes());
    bytes.extend([0, 0]);
    bytes.extend((34 + size as u64 + info.len() as u64).to_be_bytes());
    bytes.extend((info.len() as u32).to_be_bytes());
    bytes.extend((info.len() as u32).to_be_bytes());
    bytes.extend(0xc0u32.to_be_bytes());
    bytes.extend(container);
    bytes.extend(texture);
    bytes.extend(info);
    bytes
}
