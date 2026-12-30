fn words(bytes: &mut Vec<u8>, values: &[u32]) -> u32 {
    let start = bytes.len() as u32;
    bytes.extend(values.iter().flat_map(|v| v.to_le_bytes()));
    start
}

fn string(bytes: &mut Vec<u8>, value: &[u8]) -> u32 {
    words(bytes, &[value.len() as u32]);
    let start = bytes.len() as u32;
    bytes.extend(value);
    start
}

/// Returns the catalog and the first compound node for corruption tests.
pub fn catalog(version: u32) -> (Vec<u8>, usize) {
    let mut b = vec![];
    words(&mut b, &[0x0de3_8942, version, 0]);
    let name = string(&mut b, b"System.String");
    let ty = words(&mut b, &[0, name]);
    let key = string(&mut b, b"draft");
    let object = words(&mut b, &[key, '/' as u32]);
    let pair = words(&mut b, &[ty, object]);
    let dir = string(&mut b, b"assets");
    let wide: Vec<_> = "星.png".encode_utf16().flat_map(u16::to_le_bytes).collect();
    let file = string(&mut b, &wide) | 0x8000_0000;
    let (first, last) = if version == 1 {
        (dir, file)
    } else {
        (file, dir)
    };
    let tail = words(&mut b, &[last, u32::MAX]);
    let path = words(&mut b, &[first, tail]);
    let bundle = string(&mut b, b"aa/skills_assets_all.bundle");
    let dependency = words(&mut b, &[0, bundle, 0, u32::MAX]);
    let deps = words(&mut b, &[4, dependency]) + 4;
    let location = words(&mut b, &[0, path | 0x4000_0000, 0, deps]);
    let locations = words(&mut b, &[4, location]) + 4;
    let keys = words(&mut b, &[8, pair, locations]) + 4;
    b[8..12].copy_from_slice(&keys.to_le_bytes());
    (b, path as usize)
}
