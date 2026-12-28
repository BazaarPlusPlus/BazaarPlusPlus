#!/usr/bin/env python3
"""Optimize a staged Unity Data directory in place, never the Steam installation."""
import argparse
from collections import Counter, defaultdict
from concurrent.futures import ProcessPoolExecutor
import errno
from functools import lru_cache
import gc
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import time
import warnings

ROOT = Path(__file__).resolve().parents[1]
CACHE = Path(os.getenv('BPP_IOS_ASTC_CACHE', '~/.cache/bpp-ios/astc-v1')).expanduser()
POLICY = 'v3-vram-balanced'
BUILD_DIGEST = hashlib.sha256(
    Path(__file__).read_bytes()
    + (ROOT / 'tools/requirements-astc.txt').read_bytes()
    + (ROOT / 'game/game.json').read_bytes()
).digest()
TRAILERS = 'trailers_assets_all.bundle'
CRISP = ('ui_', 'icon', 'rank', 'cardui_', 'emblem', 'sactx-')
CRISP_TOKENS = ('tatlas', '_ui_')
COARSE_BUNDLES = (
    'card_',
    'skin_',
    'board_',
    'encounter_',
    'stash_',
    'scenes_',
    'bank_',
    'carpet_',
    'cardback_',
    'textures_',
    'projectiles_',
)
NORMAL_SUFFIXES = ('_n', '_tn', '_normal', '_nrm')
ASTC_TIERS = {
    'ASTC_4x4': (4, 48),
    'ASTC_5x5': (5, 49),
    'ASTC_6x6': (6, 50),
    'ASTC_8x8': (8, 51),
}
FORMATS = {3, 4, 10, 12, 25, 28, 29}


def is_crisp_ui(bundle, sprite):
    return (
        bundle.startswith(CRISP)
        or sprite.startswith(CRISP)
        or sprite.endswith(('_tui', '_ui'))
        or any(token in sprite for token in CRISP_TOKENS)
    )


def is_normal_map(sprite):
    return sprite.endswith(NORMAL_SUFFIXES) or 'normalmap' in sprite


def policy(texture, name):
    if texture.m_TextureFormat == 1:
        return 'Alpha8'
    if texture.m_IsReadable:
        return 'IsReadable'
    if texture.m_TextureFormat not in FORMATS:
        return 'other'
    bundle = name.lower()
    sprite = texture.m_Name.lower()
    max_dim = max(texture.m_Width, texture.m_Height)
    if max_dim <= 256:
        return 'ASTC_4x4'
    if is_crisp_ui(bundle, sprite):
        return 'ASTC_5x5' if max_dim >= 2048 else 'ASTC_4x4'
    if max_dim >= 1024 and bundle.startswith(COARSE_BUNDLES) and not is_normal_map(sprite):
        return 'ASTC_8x8'
    return 'ASTC_6x6'


def blocks(width, height, block):
    return ((width + block - 1) // block) * ((height + block - 1) // block)


@lru_cache(None)
def encoder(block, srgb):
    import astc_encoder as astc
    # Arm astcenc -cs / -cl, one thread per worker. Reuse the search tables across mips.
    profile = astc.ASTCProfile.LDR_SRGB if srgb else astc.ASTCProfile.LDR
    config = astc.ASTCConfig(profile, block, block, quality=astc.ASTCQualityPreset.FAST)
    return astc.ASTCContext(config, threads=1)


def encode(texture, data, block):
    import struct
    import astc_encoder as astc
    import texture2ddecoder

    width, height = texture.m_Width, texture.m_Height
    if min(width, height, texture.m_MipCount) < 1:
        raise ValueError('empty dimensions or mip chain')
    context = encoder(block, texture.m_ColorSpace == 1)
    fmt = texture.m_TextureFormat
    offset = 0
    result = bytearray()
    for level in range(texture.m_MipCount):
        # Unity stores rows bottom-up. Pass them straight through, including straight alpha.
        if fmt in (3, 4):
            size = width * height * fmt
            raw = data[offset:offset + size]
            if len(raw) != size:
                raise ValueError(f'incomplete mip {level}')
            if fmt == 4:
                rgba = raw
            else:
                rgba = bytearray(width * height * 4)
                rgba[0::4] = raw[0::3]
                rgba[1::4] = raw[1::3]
                rgba[2::4] = raw[2::3]
                rgba[3::4] = b'\xff' * (width * height)
                rgba = bytes(rgba)
        else:
            decoder, block_bytes = {
                10: (texture2ddecoder.decode_bc1, 8),
                28: (texture2ddecoder.decode_bc1, 8),
                12: (texture2ddecoder.decode_bc3, 16),
                29: (texture2ddecoder.decode_bc3, 16),
                25: (texture2ddecoder.decode_bc7, 16),
            }[fmt]
            size = blocks(width, height, 4) * block_bytes
            raw = (texture2ddecoder.unpack_unity_crunch(data, level) if fmt in (28, 29)
                   else data[offset:offset + size])
            if len(raw) != size:
                raise ValueError(f'incomplete mip {level}')
            bgra = decoder(raw, width, height)
            if len(bgra) != width * height * 4:
                raise ValueError(f'invalid decoded mip {level}')
            rgba = bytearray(bgra)
            rgba[0::4], rgba[2::4] = bgra[2::4], bgra[0::4]
            if fmt in (10, 28):
                # texture2ddecoder.decode_bc1 emits opaque black for BC1 index-3 pixels when c0 <= c1.
                bw = (width + 3) // 4
                for index, (c0, c1, bits) in enumerate(struct.iter_unpack('<HHI', raw)):
                    if c0 > c1:
                        continue
                    mask = (bits & (bits >> 1)) & 0x55555555
                    if not mask:
                        continue
                    by, bx = divmod(index, bw)
                    x0, y0 = bx * 4, by * 4
                    for dy in range(min(4, height - y0)):
                        row = (y0 + dy) * width
                        for dx in range(min(4, width - x0)):
                            if mask & (1 << (2 * (dy * 4 + dx))):
                                pos = (row + x0 + dx) * 4
                                rgba[pos:pos + 4] = b'\x00\x00\x00\x00'
            rgba = bytes(rgba)
        offset += size
        image = astc.ASTCImage(astc.ASTCType.U8, width, height, data=rgba)
        encoded = context.compress(image, astc.ASTCSwizzle())
        if len(encoded) != blocks(width, height, block) * 16:
            raise ValueError(f'invalid encoded mip {level}')
        result.extend(encoded)
        width, height = max(1, width // 2), max(1, height // 2)
    if fmt not in (28, 29) and offset != len(data):
        raise ValueError('unexpected source mip layout')
    return bytes(result)


def replace_stream(bundle, name, data):
    from UnityPy.streams import EndianBinaryReader
    reader = EndianBinaryReader(data)
    reader.flags = bundle.files[name].flags
    bundle.files[name] = reader


def blank_video():
    # A zero-length stream leaves the intro waiting forever for VideoPlayer.loopPointReached.
    with tempfile.TemporaryDirectory() as tmp:
        path = Path(tmp) / 'blank.webm'
        subprocess.run(['ffmpeg', '-v', 'error', '-f', 'lavfi', '-i', 'color=c=black:s=32x18:r=30',
                        '-frames:v', '6', '-an', '-c:v', 'libvpx', '-threads', '1', '-bitexact', str(path)],
                       check=True)
        return path.read_bytes()


def strip_trailers(env):
    # Keep catalog keys, AssetBundle container and VideoClip IDs resolvable.
    video = blank_video()
    streams = set()
    for obj in env.objects:
        if obj.type.name == 'VideoClip':
            clip = obj.read()
            ref = clip.m_ExternalResources
            streams.add(Path(ref.m_Source).name)
            ref.m_Offset, ref.m_Size = 0, len(video)
            clip.Width = clip.m_ProxyWidth = 32
            clip.Height = clip.m_ProxyHeight = 18
            clip.m_FrameRate, clip.m_FrameCount = 30.0, 6
            clip.m_AudioChannelCount, clip.m_AudioLanguage, clip.m_AudioSampleRate = [], [], []
            clip.save()
    for name in streams:
        replace_stream(env.file, name, video)
    return len(streams)


def convert(texture, data, name, counts):
    import astc_encoder as astc
    tier = policy(texture, name)
    if tier in ASTC_TIERS:
        block, texture_format = ASTC_TIERS[tier]
        try:
            data = encode(texture, data, block)
        except (ValueError, OSError, RuntimeError, astc.ASTCError) as error:
            print(f'Keeping {name}/{texture.m_Name}: {error}', flush=True)
            tier = 'failed'
        else:
            texture.m_TextureFormat = texture_format
            texture.m_CompleteImageSize = len(data)
    counts[tier] += 1
    return data


def collect_streams(source, env, counts):
    streams = defaultdict(list)
    # Mesh and cubemap data are interleaved with Texture2Ds in the same .resS.
    for obj in env.objects:
        if obj.type.name not in ('Texture2D', 'Mesh', 'Cubemap', 'Texture2DArray', 'Texture3D', 'CubemapArray'):
            continue
        asset = obj.read()
        stream = asset.m_StreamData
        if stream and stream.size:
            streams[Path(stream.path).name].append(asset)
        elif obj.type.value == 28:
            data = convert(asset, asset.image_data, source.name, counts)
            if data is not asset.image_data:
                asset.image_data = data
                asset.save()

    return streams


def repack(source, env, output, counts):
    bundle = source.suffix == '.bundle'
    for name, assets in collect_streams(source, env, counts).items():
        if not any(a.object_reader.type.value == 28 for a in assets):
            continue
        original = env.file.files[name].bytes if bundle else (source.parent / name).read_bytes()
        packed = bytearray()
        cursor = 0
        for asset in sorted(assets, key=lambda a: a.m_StreamData.offset):
            stream = asset.m_StreamData
            if cursor != stream.offset:
                raise ValueError(f'{source.name}: unaccounted stream bytes at {cursor}')
            end = cursor + stream.size
            data = original[cursor:end]
            cursor = (end + 15) & ~15
            if asset.object_reader.type.value == 28:
                data = convert(asset, data, source.name, counts)
            stream.offset, stream.size = len(packed), len(data)
            packed.extend(data)
            packed.extend(bytes(-len(packed) % 16))
            asset.save()
        if cursor != len(original):
            raise ValueError(f'{source.name}: unexpected stream length')
        if bundle:
            replace_stream(env.file, name, bytes(packed))
        else:
            (output / name).write_bytes(packed)


def optimize(source, output):
    UnityPy = unity_py()
    counts = Counter()
    env = UnityPy.load(str(source))
    if source.name == TRAILERS:
        counts['trailer_streams'] = strip_trailers(env)
    else:
        repack(source, env, output, counts)
    if any(counts[tier] for tier in ASTC_TIERS) or counts['trailer_streams']:
        (output / source.name).write_bytes(env.file.save(packer='lz4'))
    return counts


def cache_key(source):
    digest = hashlib.sha256(BUILD_DIGEST)
    version = 'webm-v1' if source.name == TRAILERS else POLICY
    digest.update(f'{version}/{source.name}\0'.encode())
    files = [source]
    if source.suffix == '.assets':
        sidecar = source.with_suffix('.assets.resS')
        if sidecar.exists():
            files.append(sidecar)
    for path in files:
        digest.update(path.stat().st_size.to_bytes(8, 'little'))
        with path.open('rb') as f:
            for chunk in iter(lambda: f.read(1024 * 1024), b''):
                digest.update(chunk)
    return digest.hexdigest()


def process(source):
    entry = CACHE / cache_key(source)
    hit = entry.is_dir()
    if not hit:
        with tempfile.TemporaryDirectory(dir=CACHE) as tmp:
            counts = optimize(source, Path(tmp))
            (Path(tmp) / 'counts.json').write_text(json.dumps(counts))
            try:
                Path(tmp).rename(entry)
            except OSError as error:
                # Another build may have published this complete entry first.
                if error.errno not in (errno.ENOTEMPTY, errno.EEXIST) or not entry.is_dir():
                    raise
        gc.collect()  # Release UnityPy's cyclic references to the decompressed bundle.
    for path in entry.iterdir():
        if path.name != 'counts.json':
            shutil.copyfile(path, source.parent / path.name)
    return hit, json.loads((entry / 'counts.json').read_text())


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


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('data', type=Path)
    parser.add_argument('--no-astc', action='store_true')
    parser.add_argument('--keep-trailers', action='store_true')
    args = parser.parse_args()
    start = time.monotonic()
    folder = args.data / 'Raw/aa/StandaloneOSX'
    trailer = folder / TRAILERS
    files = [trailer] if trailer.exists() and not args.keep_trailers else []
    if not args.no_astc:
        files += [p for p in folder.glob('*.bundle') if p != trailer]
        files += sorted(args.data.glob('*.assets'))
    files.sort(key=lambda f: -f.stat().st_size)
    CACHE.mkdir(parents=True, exist_ok=True)
    counts = Counter()
    hits = 0
    with ProcessPoolExecutor(max_workers=min(os.cpu_count() or 1, 16)) as pool:
        for hit, stats in pool.map(process, files):
            hits += hit
            counts.update(stats)
    print(f'Optimized {len(files)} files in {time.monotonic() - start:.2f}s, {hits} cached: {dict(counts)}')


if __name__ == '__main__':
    main()
