"""Shared UnityPy loading and aligned Unity resource stream rewriting."""
from functools import lru_cache
import json
import os
from pathlib import Path
import warnings

ROOT = Path(__file__).resolve().parents[1]
TRAILERS = 'trailers_assets_all.bundle'
STREAMED_TYPES = ('Texture2D', 'Mesh', 'Cubemap', 'Texture2DArray', 'Texture3D', 'CubemapArray')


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


def repack_stream(source, original, assets, transform):
    """Rewrite an entire .resS in offset order. Returning None drops an asset."""
    packed = bytearray()
    cursor = 0
    for asset in sorted(assets, key=lambda a: a.m_StreamData.offset):
        stream = asset.m_StreamData
        if cursor != stream.offset:
            raise ValueError(f'{source.name}: unaccounted stream bytes at {cursor}')
        end = cursor + stream.size
        data = transform(asset, original[cursor:end])
        cursor = (end + 15) & ~15
        if data is None:
            continue
        stream.offset, stream.size = len(packed), len(data)
        packed.extend(data)
        packed.extend(bytes(-len(packed) % 16))
        asset.save()
    if cursor != len(original):
        raise ValueError(f'{source.name}: unexpected stream length')
    return packed
