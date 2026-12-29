#!/usr/bin/env python3
"""Deduplicate identical SpriteAtlas Texture2Ds in staged AssetBundles against sharedassets0.assets."""
import argparse
from collections import Counter, defaultdict
from concurrent.futures import ProcessPoolExecutor
from functools import lru_cache
import hashlib
import json
import os
from pathlib import Path
import tempfile
import time
import warnings

ROOT = Path(__file__).resolve().parents[1]
SHAREDASSETS0 = 'sharedassets0.assets'
TRAILERS = 'trailers_assets_all.bundle'
STREAMED_TYPES = ('Texture2D', 'Mesh', 'Cubemap', 'Texture2DArray', 'Texture3D', 'CubemapArray')
SAFE_CONSUMERS = frozenset({'SpriteAtlas', 'AssetBundle'})
UNITY_BUNDLE_MAGIC = (b'UnityFS\x00', b'UnityRaw\x00', b'UnityWeb\x00')
EXCLUDED_TEX_TREE_KEYS = frozenset({'m_StreamData', 'image data'})


@lru_cache(None)
def unity_py():
    try:
        import UnityPy
    except ImportError as error:
        raise SystemExit('Install tools/requirements-astc.txt in ~/.cache/bpp-ios/astc-venv (see README.md)') from error
    from UnityPy.exceptions import UnityVersionFallbackWarning
    UnityPy.config.FALLBACK_UNITY_VERSION = json.loads((ROOT / 'game/game.json').read_text())['unityVersion']
    warnings.filterwarnings('ignore', category=UnityVersionFallbackWarning)
    return UnityPy


def parse_workers(raw=None):
    if raw is None:
        raw = os.getenv('BPP_ASTC_WORKERS', '')
    text = raw.strip()
    if not text:
        return min(os.cpu_count() or 1, 16)
    try:
        value = int(text)
    except ValueError as error:
        raise ValueError(f'Invalid BPP_ASTC_WORKERS={raw!r}: expected non-negative integer') from error
    if value < 0:
        raise ValueError(f'Invalid BPP_ASTC_WORKERS={raw!r}: expected non-negative integer')
    return value or min(os.cpu_count() or 1, 16)


def replace_stream(bundle, name, data):
    from UnityPy.streams import EndianBinaryReader
    reader = EndianBinaryReader(data)
    reader.flags = bundle.files[name].flags
    bundle.files[name] = reader


def _canonicalize_tree(node):
    if node is None:
        return ('none', None)
    if isinstance(node, bool):
        return ('bool', node)
    if isinstance(node, int):
        return ('int', node)
    if isinstance(node, float):
        return ('float', repr(node))
    if isinstance(node, str):
        return ('str', node)
    if isinstance(node, (bytes, bytearray, memoryview)):
        raw = bytes(node)
        return ('bytes', len(raw), hashlib.sha256(raw).digest())
    if isinstance(node, dict):
        return ('dict', tuple((str(k), _canonicalize_tree(v)) for k, v in sorted(node.items())))
    if isinstance(node, (list, tuple)):
        return ('list', tuple(_canonicalize_tree(item) for item in node))
    raise TypeError(f'Unsupported typetree value type: {type(node).__name__}')


def _read_stream_bytes(obj, stream_path, offset, size, data_dir=None, stream_cache=None):
    stream_name = Path(stream_path).name
    bundle_files = getattr(getattr(obj.assets_file, 'parent', None), 'files', None)
    if bundle_files is not None and stream_name in bundle_files:
        blob = bundle_files[stream_name].bytes
    elif data_dir is not None:
        if stream_cache is not None and stream_name in stream_cache:
            blob = stream_cache[stream_name]
        else:
            sidecar = data_dir / stream_name
            if not sidecar.is_file():
                return None
            blob = sidecar.read_bytes()
            if stream_cache is not None:
                stream_cache[stream_name] = blob
    else:
        return None
    end = offset + size
    if offset < 0 or size < 0 or end > len(blob):
        return None
    return blob[offset:end]


def _texture_raw_bytes_from_tree(obj, tree, data_dir=None, stream_cache=None):
    stream = tree.get('m_StreamData')
    if isinstance(stream, dict) and stream.get('size', 0):
        return _read_stream_bytes(
            obj,
            stream.get('path', ''),
            int(stream.get('offset', 0)),
            int(stream['size']),
            data_dir=data_dir,
            stream_cache=stream_cache,
        )
    image_data = tree.get('image data')
    if image_data is None:
        return b''
    if isinstance(image_data, (bytes, bytearray, memoryview)):
        return bytes(image_data)
    if isinstance(image_data, list):
        return bytes(image_data)
    return None


def _asset_stream_snapshot(obj):
    asset = obj.read()
    stream = getattr(asset, 'm_StreamData', None)
    if stream and stream.size:
        stream_name = Path(stream.path).name
        raw = _read_stream_bytes(obj, stream.path, int(stream.offset), int(stream.size))
        if raw is None:
            raise ValueError(f'invalid stream range for {obj.type.name} {obj.path_id} in {stream_name}')
        return (
            obj.type.name,
            stream_name,
            len(raw),
            hashlib.sha256(raw).digest(),
            int(stream.offset),
            int(stream.size),
        )
    inline = getattr(asset, 'image_data', None)
    if inline is not None:
        raw = bytes(inline)
        return (obj.type.name, None, len(raw), hashlib.sha256(raw).digest(), None, None)
    return (obj.type.name, None, None, None, None, None)


def _texture_signature(obj, data_dir=None, stream_cache=None):
    try:
        tree = obj.read_typetree()
    except Exception:
        return None
    if not isinstance(tree, dict):
        return None
    raw = _texture_raw_bytes_from_tree(obj, tree, data_dir=data_dir, stream_cache=stream_cache)
    if not raw:
        return None
    meta = {k: v for k, v in tree.items() if k not in EXCLUDED_TEX_TREE_KEYS}
    try:
        canon = _canonicalize_tree(meta)
    except TypeError:
        return None
    return (canon, len(raw), hashlib.sha256(raw).digest())


def _iter_typetree_ptrs(node):
    if isinstance(node, dict):
        if 'm_FileID' in node and 'm_PathID' in node:
            yield node, 'm_FileID', 'm_PathID'
        elif 'fileID' in node and 'pathID' in node:
            yield node, 'fileID', 'pathID'
        for value in node.values():
            yield from _iter_typetree_ptrs(value)
    elif isinstance(node, (list, tuple)):
        for item in node:
            yield from _iter_typetree_ptrs(item)


def discover_unity_files(data_dir):
    discovered = []
    for path in sorted(data_dir.rglob('*')):
        if not path.is_file():
            continue
        rel = path.relative_to(data_dir)
        suf = path.suffix.lower()
        name = path.name
        is_bundle = False
        is_unity = False
        if suf == '.bundle':
            is_unity = is_bundle = True
        elif suf in ('.assets', '.sharedassets'):
            is_unity = True
        elif path.parent == data_dir and not suf and (name.startswith('level') or name == 'globalgamemanagers'):
            is_unity = True
        elif rel.parts[0] == 'Resources' and not suf:
            is_unity = True
        else:
            with path.open('rb') as handle:
                head = handle.read(9)
            if any(head.startswith(magic) for magic in UNITY_BUNDLE_MAGIC):
                is_unity = is_bundle = True
        if is_unity:
            is_candidate = is_bundle and rel.parts[0] == 'Raw' and name != TRAILERS
            discovered.append((path, is_candidate))
    return discovered


def index_sharedassets0_textures(data_dir):
    s0_path = data_dir / SHAREDASSETS0
    if not s0_path.is_file():
        return {}
    UnityPy = unity_py()
    env = UnityPy.load(str(s0_path))
    stream_cache = {}
    index = {}
    for obj in env.objects:
        if obj.type.name != 'Texture2D':
            continue
        sig = _texture_signature(obj, data_dir=data_dir, stream_cache=stream_cache)
        if sig is None:
            continue
        prev = index.get(sig)
        if prev is None or obj.path_id < prev:
            index[sig] = obj.path_id
    return index


def _scan_file(args):
    path, is_candidate_bundle, s0_index = args
    UnityPy = unity_py()
    try:
        env = UnityPy.load(str(path))
        assets = list(env.assets)
    except Exception:
        return path, set(), {}, True
    if not assets:
        return path, set(), {}, True
    externals = set()
    candidates = {}
    for sf in assets:
        for ext in sf.externals:
            if ext.path:
                externals.add(Path(ext.path).name.lower())
        if not is_candidate_bundle or not sf.name or sf.header.version < 6:
            continue
        local_matches = {}
        for obj in sf.objects.values():
            if obj.type.name != 'Texture2D':
                continue
            sig = _texture_signature(obj)
            if sig is not None and sig in s0_index:
                local_matches[obj.path_id] = s0_index[sig]
        if not local_matches:
            continue
        in_container = set()
        local_types = defaultdict(set)
        unreadable = False
        for obj in sf.objects.values():
            if obj.path_id in local_matches:
                continue
            try:
                tree = obj.read_typetree()
            except Exception:
                unreadable = True
                break
            for ptr, fk, pk in _iter_typetree_ptrs(tree):
                if ptr[fk] == 0 and ptr[pk] in local_matches:
                    local_types[ptr[pk]].add(obj.type.name)
            if obj.type.name == 'AssetBundle':
                entries = [entry for _, entry in tree.get('m_Container', ())]
                main_asset = tree.get('m_MainAsset')
                if isinstance(main_asset, dict):
                    entries.append(main_asset)
                for entry in entries:
                    asset = entry.get('asset')
                    if isinstance(asset, dict):
                        fk = 'm_FileID' if 'm_FileID' in asset else 'fileID'
                        pk = 'm_PathID' if 'm_PathID' in asset else 'pathID'
                        if asset.get(fk) == 0 and asset.get(pk) in local_matches:
                            in_container.add(asset[pk])
        if unreadable:
            continue
        safe = {}
        for local_pid, s0_pid in local_matches.items():
            types = local_types.get(local_pid, set())
            if (local_pid not in in_container
                    and 'SpriteAtlas' in types
                    and types <= SAFE_CONSUMERS):
                safe[local_pid] = s0_pid
        if safe:
            candidates[sf.name.lower()] = safe
    return path, externals, candidates, False


def _find_external_blocked(referencer_paths, cand_by_cab):
    UnityPy = unity_py()
    blocked = set()
    for path in referencer_paths:
        try:
            env = UnityPy.load(str(path))
            assets = list(env.assets)
        except Exception:
            assets = []
        if not assets:
            for base, mapping in cand_by_cab.items():
                for local_pid in mapping:
                    blocked.add((base, local_pid))
            return blocked
        for sf in assets:
            ext_hits = {}
            for idx, ext in enumerate(sf.externals, 1):
                if not ext.path:
                    continue
                base = Path(ext.path).name.lower()
                if base in cand_by_cab:
                    ext_hits[idx] = base
            if not ext_hits:
                continue
            for obj in sf.objects.values():
                try:
                    tree = obj.read_typetree()
                except Exception:
                    for base in ext_hits.values():
                        for local_pid in cand_by_cab[base]:
                            blocked.add((base, local_pid))
                    break
                for ptr, fk, pk in _iter_typetree_ptrs(tree):
                    base = ext_hits.get(ptr[fk])
                    if base is not None and ptr[pk] in cand_by_cab[base]:
                        blocked.add((base, ptr[pk]))
    return blocked


def _make_sharedassets_external(header):
    from UnityPy.files.SerializedFile import FileIdentifier
    from UnityPy.streams import EndianBinaryReader, EndianBinaryWriter

    writer = EndianBinaryWriter(endian=header.endian)
    if header.version >= 6:
        writer.write_string_to_null('')
    if header.version >= 5:
        writer.write_bytes(b'\x00' * 16)
        writer.write_int(0)
    writer.write_string_to_null(SHAREDASSETS0)
    return FileIdentifier(header, EndianBinaryReader(writer.bytes, endian=header.endian))


def _is_canonical_sharedassets_external(ext):
    return (
        ext.path == SHAREDASSETS0
        and ext.type == 0
        and ext.guid == b'\x00' * 16
        and (getattr(ext, 'temp_empty', None) or '') == ''
    )


def _ensure_sharedassets_external(sf):
    for idx, ext in enumerate(sf.externals, 1):
        if _is_canonical_sharedassets_external(ext):
            return idx
    sf.externals.append(_make_sharedassets_external(sf.header))
    sf.mark_changed()
    return len(sf.externals)


def _ptr_pair(node):
    fk = 'm_FileID' if 'm_FileID' in node else 'fileID'
    pk = 'm_PathID' if 'm_PathID' in node else 'pathID'
    return node.get(fk), node.get(pk)


def _assetbundle_snapshot(tree, *, mapping=None, s0_file_id=None):
    preload = []
    for entry in tree.get('m_PreloadTable', ()):
        fid, pid = _ptr_pair(entry)
        if mapping is not None and fid == 0 and pid in mapping:
            preload.append((s0_file_id, mapping[pid]))
        else:
            preload.append((fid, pid))
    container = []
    for key, entry in tree.get('m_Container', ()):
        fid, pid = _ptr_pair(entry.get('asset', {}))
        container.append((key, entry.get('preloadIndex'), entry.get('preloadSize'), fid, pid))
    main_entry = tree.get('m_MainAsset') or {}
    main_asset = main_entry.get('asset', {}) if isinstance(main_entry, dict) else {}
    mfid, mpid = _ptr_pair(main_asset) if isinstance(main_asset, dict) else (None, None)
    main_snap = (
        main_entry.get('preloadIndex') if isinstance(main_entry, dict) else None,
        main_entry.get('preloadSize') if isinstance(main_entry, dict) else None,
        mfid,
        mpid,
    )
    return preload, main_snap, container


def _verify_deduped_bundle(bundle_bytes, expected_by_cab, expected_streamed_all):
    UnityPy = unity_py()
    env = UnityPy.load(bundle_bytes)
    by_cab = {sf.name.lower(): sf for sf in env.assets}
    for cab, exp in expected_by_cab.items():
        if cab not in by_cab:
            raise ValueError(f'dedup verify: missing CAB {cab}')
        sf = by_cab[cab]
        if sf.header.version != exp['version']:
            raise ValueError(f'dedup verify: header version changed in {cab}')
        s0_fid = exp['s0_file_id']
        if not (1 <= s0_fid <= len(sf.externals)):
            raise ValueError(f'dedup verify: invalid s0 file_id {s0_fid} in {cab}')
        if not _is_canonical_sharedassets_external(sf.externals[s0_fid - 1]):
            raise ValueError(f'dedup verify: malformed FileIdentifier in {cab}')
        removed = exp['removed_pids']
        for pid in removed:
            if pid in sf.objects:
                raise ValueError(f'dedup verify: removed texture {pid} still present in {cab}')
        actual_ext_counts = Counter()
        for obj in sf.objects.values():
            tree = obj.read_typetree()
            for ptr, fk, pk in _iter_typetree_ptrs(tree):
                fid, pid = ptr[fk], ptr[pk]
                if fid == 0 and pid in removed:
                    raise ValueError(f'dedup verify: dangling local ptr to {pid} in {cab}/{obj.path_id}')
                if fid == s0_fid and pid in exp['s0_pids']:
                    actual_ext_counts[pid] += 1
            if obj.type.name == 'AssetBundle':
                if _assetbundle_snapshot(tree) != exp['ab_snapshots'][obj.path_id]:
                    raise ValueError(f'dedup verify: AssetBundle preload/container changed in {cab}/{obj.path_id}')
        if actual_ext_counts != exp['expected_ext_counts']:
            raise ValueError(
                f'dedup verify: external ptr count mismatch in {cab}: '
                f'{dict(actual_ext_counts)} != {dict(exp["expected_ext_counts"])}'
            )

    actual_streamed = {}
    stream_ranges = defaultdict(list)
    for sf in env.assets:
        cab = sf.name.lower()
        for obj in sf.objects.values():
            if obj.type.name not in STREAMED_TYPES:
                continue
            kind, sname, slen, shash, soff, ssize = _asset_stream_snapshot(obj)
            actual_streamed[(cab, obj.path_id)] = (kind, sname, slen, shash)
            if sname is not None:
                if soff % 16 != 0:
                    raise ValueError(f'dedup verify: unaligned stream offset {soff} in {cab}/{obj.path_id}')
                stream_ranges[sname].append((soff, ssize))
    if actual_streamed != expected_streamed_all:
        raise ValueError('dedup verify: surviving streamed/inline asset mismatch across bundle')
    bundle_files = getattr(env.file, 'files', None) or {}
    for sname, ranges in stream_ranges.items():
        if sname not in bundle_files:
            raise ValueError(f'dedup verify: missing stream {sname}')
        total_len = len(bundle_files[sname].bytes)
        cursor = 0
        for soff, ssize in sorted(ranges):
            if cursor != soff:
                raise ValueError(f'dedup verify: stream gap/overlap in {sname} at {cursor} vs {soff}')
            cursor = (soff + ssize + 15) & ~15
        if cursor != total_len:
            raise ValueError(f'dedup verify: stream length mismatch in {sname}: {cursor} != {total_len}')


def rewrite_dedup_bundle(bundle_path, cab_mappings):
    UnityPy = unity_py()
    env = UnityPy.load(str(bundle_path))
    removed_keys = {(cab, pid) for cab, mapping in cab_mappings.items() for pid in mapping}
    expected_streamed_all = {}
    for sf in env.assets:
        cab = sf.name.lower()
        for obj in sf.objects.values():
            if obj.type.name not in STREAMED_TYPES:
                continue
            if (cab, obj.path_id) in removed_keys:
                continue
            kind, sname, slen, shash, _, _ = _asset_stream_snapshot(obj)
            expected_streamed_all[(cab, obj.path_id)] = (kind, sname, slen, shash)

    expected_by_cab = {}
    removed_count = 0
    bytes_saved = 0
    for sf in env.assets:
        cab = sf.name.lower()
        mapping = cab_mappings.get(cab)
        if not mapping:
            continue
        s0_file_id = _ensure_sharedassets_external(sf)
        ab_snapshots = {}
        s0_pids = set(mapping.values())
        pre_ext_counts = Counter()
        for obj in sf.objects.values():
            if obj.path_id in mapping:
                continue
            tree = obj.read_typetree()
            if obj.type.name == 'AssetBundle':
                ab_snapshots[obj.path_id] = _assetbundle_snapshot(
                    tree, mapping=mapping, s0_file_id=s0_file_id
                )
            for ptr, fk, pk in _iter_typetree_ptrs(tree):
                if ptr[fk] == s0_file_id and ptr[pk] in s0_pids:
                    pre_ext_counts[ptr[pk]] += 1

        rewritten_by_local = Counter()
        expected_ext_counts = Counter(pre_ext_counts)
        for obj in sf.objects.values():
            if obj.path_id in mapping or obj.type.name not in SAFE_CONSUMERS:
                continue
            tree = obj.read_typetree()
            changed = False
            for ptr, fk, pk in _iter_typetree_ptrs(tree):
                if ptr[fk] == 0 and ptr[pk] in mapping:
                    local_pid = ptr[pk]
                    s0_pid = mapping[local_pid]
                    ptr[fk] = s0_file_id
                    ptr[pk] = s0_pid
                    rewritten_by_local[local_pid] += 1
                    expected_ext_counts[s0_pid] += 1
                    changed = True
            if changed:
                obj.save_typetree(tree)

        missing = [pid for pid in mapping if rewritten_by_local[pid] == 0]
        if missing:
            raise ValueError(f'{bundle_path.name}: unreferenced dedup candidates {missing}')

        expected_by_cab[cab] = {
            'version': sf.header.version,
            's0_file_id': s0_file_id,
            'removed_pids': set(mapping),
            's0_pids': s0_pids,
            'expected_ext_counts': expected_ext_counts,
            'ab_snapshots': ab_snapshots,
        }

    streams = defaultdict(list)
    for obj in env.objects:
        if obj.type.name not in STREAMED_TYPES:
            continue
        asset = obj.read()
        stream = asset.m_StreamData
        key = (obj.assets_file.name.lower(), obj.path_id)
        if stream and stream.size:
            streams[Path(stream.path).name].append((key, asset))
        elif key in removed_keys:
            bytes_saved += len(bytes(getattr(asset, 'image_data', b'')))

    for stream_name, entries in streams.items():
        if not any(key in removed_keys for key, _ in entries):
            continue
        original = env.file.files[stream_name].bytes
        packed = bytearray()
        cursor = 0
        for key, asset in sorted(entries, key=lambda item: item[1].m_StreamData.offset):
            stream = asset.m_StreamData
            if cursor != stream.offset:
                raise ValueError(f'{bundle_path.name}: unaccounted stream bytes at {cursor}')
            end = cursor + stream.size
            data = original[cursor:end]
            cursor = (end + 15) & ~15
            if key in removed_keys:
                bytes_saved += len(data)
                continue
            stream.offset, stream.size = len(packed), len(data)
            packed.extend(data)
            packed.extend(bytes(-len(packed) % 16))
            asset.save()
            asset.object_reader.assets_file.mark_changed()
        if cursor != len(original):
            raise ValueError(f'{bundle_path.name}: unexpected stream length')
        replace_stream(env.file, stream_name, bytes(packed))

    for sf in env.assets:
        mapping = cab_mappings.get(sf.name.lower())
        if not mapping:
            continue
        for local_pid in mapping:
            del sf.objects[local_pid]
            removed_count += 1
        sf.mark_changed()

    out_bytes = env.file.save(packer='lz4')
    _verify_deduped_bundle(out_bytes, expected_by_cab, expected_streamed_all)
    tmp_path = None
    try:
        with tempfile.NamedTemporaryFile(dir=bundle_path.parent, delete=False) as tmp:
            tmp_path = Path(tmp.name)
            tmp.write(out_bytes)
        os.replace(tmp_path, bundle_path)
    except Exception:
        if tmp_path is not None:
            tmp_path.unlink(missing_ok=True)
        raise
    return removed_count, bytes_saved


def dedup_sharedassets(data_dir, workers=1):
    s0_index = index_sharedassets0_textures(data_dir)
    if not s0_index:
        return 0, 0, []
    try:
        discovered = discover_unity_files(data_dir)
    except OSError as error:
        print(f'Skipping sharedassets0 dedup: unreadable file during discovery: {error}', flush=True)
        return 0, 0, []
    if not discovered:
        return 0, 0, []
    scan_tasks = [(path, is_cand, s0_index if is_cand else {}) for path, is_cand in discovered]
    if workers > 1 and len(scan_tasks) > 1:
        with ProcessPoolExecutor(max_workers=workers) as pool:
            results = list(pool.map(_scan_file, scan_tasks))
    else:
        results = [_scan_file(task) for task in scan_tasks]

    # Fail closed if any expected Unity file in Data could not be parsed for external references.
    unreadable_files = [path for path, _, _, unreadable in results if unreadable]
    if unreadable_files:
        print(
            f'Skipping sharedassets0 dedup: unreadable Unity file(s): {[p.name for p in unreadable_files[:5]]}',
            flush=True,
        )
        return 0, 0, []

    cand_by_bundle = {}
    cand_by_cab = {}
    for path, _, candidates, _ in results:
        if not candidates:
            continue
        cand_by_bundle[path] = candidates
        for cab, mapping in candidates.items():
            cand_by_cab.setdefault(cab, {}).update(mapping)
    if not cand_by_cab:
        return 0, 0, []

    cand_cabs = set(cand_by_cab)
    referencers = [path for path, externals, _, _ in results if externals & cand_cabs]
    blocked = _find_external_blocked(referencers, cand_by_cab)

    total_removed = 0
    total_saved = 0
    touched = []
    for bundle_path, cab_map in sorted(cand_by_bundle.items()):
        filtered = {}
        for cab, mapping in cab_map.items():
            safe = {pid: s0_pid for pid, s0_pid in mapping.items() if (cab, pid) not in blocked}
            if safe:
                filtered[cab] = safe
        if not filtered:
            continue
        removed, saved = rewrite_dedup_bundle(bundle_path, filtered)
        total_removed += removed
        total_saved += saved
        touched.append(bundle_path.name)
    return total_removed, total_saved, touched


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('data', type=Path)
    args = parser.parse_args()
    try:
        workers = parse_workers()
    except ValueError as error:
        parser.error(str(error))
    start = time.monotonic()
    removed, saved, touched = dedup_sharedassets(args.data, workers=workers)
    print(
        f'Deduplicated {removed} sharedassets0 Texture2Ds across {len(touched)} bundle(s) '
        f'({saved / (1024 * 1024):.2f} MiB raw) in {time.monotonic() - start:.2f}s: {touched}',
        flush=True,
    )


if __name__ == '__main__':
    main()
