#!/usr/bin/env python3
"""Optimize a staged Unity Data directory in place, never the Steam installation."""
import argparse
from array import array
from collections import Counter, defaultdict
from concurrent.futures import ProcessPoolExecutor
import errno
from functools import lru_cache
import gc
import hashlib
import importlib.metadata
import json
import math
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import time
import warnings

ROOT = Path(__file__).resolve().parents[1]
CACHE = Path(os.getenv('BPP_IOS_ASTC_CACHE', '~/.cache/bpp-ios/astc-v1')).expanduser()
POLICY = 'v4-vram-mobile'


def _pillow_version():
    try:
        return importlib.metadata.version('pillow').encode()
    except importlib.metadata.PackageNotFoundError:
        return b'no-pillow'


BUILD_DIGEST = hashlib.sha256(
    Path(__file__).read_bytes()
    + (ROOT / 'tools/requirements-astc.txt').read_bytes()
    + (ROOT / 'game/game.json').read_bytes()
    + _pillow_version()
).digest()
TRAILERS = 'trailers_assets_all.bundle'
CRISP = ('ui_', 'icon', 'rank', 'cardui_', 'emblem', 'sactx-')
CRISP_TOKENS = ('tatlas', '_ui_')
COARSE_UI_PREVIEW_TOKENS = ('_storeimage_tui', '_previewcollection_tui')
COARSE_UI_BG_TOKENS = ('_bg_', '_curtain_', '_scroll_')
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
COARSE_EXTRA_BUNDLES = ('rewards_', 'cardframes_', 'encounterframes_')
VFX_BUNDLES = ('textures_', 'projectiles_')
NORMAL_SUFFIXES = ('_n', '_tn', '_normal', '_nrm')
DATA_NAME_TOKENS = ('mrao', 'mask', 'noise', 'glint', 'flow', 'lut', 'ramp', 'sdf', 'font')
CARD_COLOR_SLOTS = frozenset({'_MainTex'})
FRAME_COLOR_SLOTS = frozenset({'_Base_Color', '_BaseMap'})
BOARD_COLOR_SLOTS = frozenset({'_BaseMap', '_Base_Map', '_Base_Color', '_MainTex', '_Albedo', '_Texture'})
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


def is_coarse_ui_atlas(sprite):
    if any(token in sprite for token in COARSE_UI_PREVIEW_TOKENS):
        return True
    if 'endofrun_tatlas' in sprite or 'battlepass_tatlas' in sprite or 'playerprofile_tatlas' in sprite:
        return True
    return sprite.endswith('_tui') and any(token in sprite for token in COARSE_UI_BG_TOKENS)


def is_normal_map(sprite):
    return sprite.endswith(NORMAL_SUFFIXES) or 'normalmap' in sprite


def downsample_mode(texture, name, *, is_sprite=False, material_slots=()):
    if is_sprite or texture.m_IsReadable or texture.m_TextureFormat not in FORMATS:
        return None
    # iOS enforces globalTextureMipmapLimit >= 1; skip multi-mip textures to avoid double halving.
    if getattr(texture, 'm_MipCount', 0) != 1:
        return None
    if getattr(texture, 'm_ImageCount', 0) != 1 or getattr(texture, 'm_TextureDimension', 0) != 2:
        return None
    settings = getattr(texture, 'm_TextureSettings', None)
    if settings is None or getattr(settings, 'm_FilterMode', 0) == 0:
        return None
    width, height = texture.m_Width, texture.m_Height
    min_dim, max_dim = min(width, height), max(width, height)
    if min_dim < 256 or max_dim > min_dim * 4:
        return None
    bundle = name.lower()
    sprite = texture.m_Name.lower()
    if is_crisp_ui(bundle, sprite):
        return None
    slots = set(material_slots)
    if not slots:
        return None
    if (texture.m_ColorSpace == 1
            and not is_normal_map(sprite)
            and not any(token in sprite for token in DATA_NAME_TOKENS)):
        if bundle.startswith('card_') and max_dim >= 1024 and slots <= CARD_COLOR_SLOTS:
            return 'color_card'
        if bundle.startswith(('cardframes_', 'encounterframes_')) and max_dim >= 2048 and slots <= FRAME_COLOR_SLOTS:
            return 'color'
        if bundle.startswith('board_') and max_dim >= 2048 and slots <= BOARD_COLOR_SLOTS:
            return 'color_board'
    elif (texture.m_ColorSpace == 0
          and is_normal_map(sprite)
          and bundle.startswith(('cardframes_', 'encounterframes_'))
          and max_dim >= 2048
          and slots == {'_NormalMap'}):
        return 'normal_dxt5nm'
    return None


def policy(texture, name, *, width=None, height=None, downsample=None, min_sprite_dim=None):
    if texture.m_TextureFormat == 1:
        return 'Alpha8'
    if texture.m_IsReadable:
        return 'IsReadable'
    if texture.m_TextureFormat not in FORMATS:
        return 'other'
    bundle = name.lower()
    sprite = texture.m_Name.lower()
    max_dim = max(
        texture.m_Width if width is None else width,
        texture.m_Height if height is None else height,
    )
    if bundle.startswith('skills_') and 129 <= max_dim <= 256:
        return 'ASTC_6x6'
    if is_crisp_ui(bundle, sprite):
        if max_dim >= 2048 and (is_coarse_ui_atlas(sprite) or (min_sprite_dim is not None and min_sprite_dim >= 100.0)):
            return 'ASTC_8x8'
        return 'ASTC_6x6' if max_dim >= 1024 else 'ASTC_4x4'
    if max_dim <= 128:
        return 'ASTC_4x4'
    if max_dim <= 256:
        return 'ASTC_6x6' if bundle.startswith(COARSE_BUNDLES) else 'ASTC_4x4'
    if is_normal_map(sprite):
        return 'ASTC_6x6'
    if downsample in ('color_card', 'normal_dxt5nm'):
        return 'ASTC_6x6'
    if downsample == 'color':
        return 'ASTC_8x8'
    if downsample == 'color_board':
        return 'ASTC_8x8' if max_dim >= 2048 else 'ASTC_6x6'
    if max_dim >= 512 and bundle.startswith(VFX_BUNDLES):
        return 'ASTC_8x8'
    if max_dim >= 1024 and bundle.startswith(COARSE_BUNDLES + COARSE_EXTRA_BUNDLES):
        return 'ASTC_8x8'
    return 'ASTC_6x6'


def blocks(width, height, block):
    return ((width + block - 1) // block) * ((height + block - 1) // block)


def expected_astc_size(width, height, mip_count, block):
    total = 0
    for _ in range(mip_count):
        total += blocks(width, height, block) * 16
        width, height = max(1, width // 2), max(1, height // 2)
    return total


_DXT5NM_XY_LUT = tuple(v * (2.0 / 255.0) - 1.0 for v in range(256))


@lru_cache(1)
def _dxt5nm_nz_lut():
    lut = array('f', [0.0]) * 65536
    xy = _DXT5NM_XY_LUT
    sqrt = math.sqrt
    for a in range(256):
        nx2 = xy[a] * xy[a]
        base = a << 8
        for g in range(256):
            z2 = 1.0 - nx2 - xy[g] * xy[g]
            if z2 > 0.0:
                lut[base | g] = sqrt(z2)
    return lut


def _sample_grid_offsets(width, height, grid):
    gx, gy = min(width, grid), min(height, grid)
    for j in range(gy):
        y = (j * height + height // 2) // gy
        row = y * width
        for i in range(gx):
            x = (i * width + width // 2) // gx
            yield (row + x) * 4


def _is_dxt5nm_rgba(rgba, width, height):
    for off in _sample_grid_offsets(width, height, 32):
        if rgba[off] < 240 or abs(rgba[off + 1] - rgba[off + 2]) > 16:
            return False
    return True


def _downsample_dxt5nm(rgba, width, height, out_w, out_h):
    if not _is_dxt5nm_rgba(rgba, width, height):
        return None
    from PIL import Image
    xy_lut = _DXT5NM_XY_LUT
    nz_lut = _dxt5nm_nz_lut()
    a_ch = rgba[3::4]
    g_ch = rgba[1::4]
    nx_src = array('f', (xy_lut[v] for v in a_ch))
    ny_src = array('f', (xy_lut[v] for v in g_ch))
    nz_src = array('f', (nz_lut[(a << 8) | g] for a, g in zip(a_ch, g_ch)))
    nx_ds = array('f')
    ny_ds = array('f')
    nz_ds = array('f')
    nx_ds.frombytes(Image.frombuffer('F', (width, height), nx_src, 'raw', 'F', 0, 1).resize((out_w, out_h), Image.Resampling.BOX).tobytes())
    ny_ds.frombytes(Image.frombuffer('F', (width, height), ny_src, 'raw', 'F', 0, 1).resize((out_w, out_h), Image.Resampling.BOX).tobytes())
    nz_ds.frombytes(Image.frombuffer('F', (width, height), nz_src, 'raw', 'F', 0, 1).resize((out_w, out_h), Image.Resampling.BOX).tobytes())
    count = out_w * out_h
    out = bytearray(count * 4)
    out[0::4] = b'\xff' * count
    sqrt = math.sqrt
    for i, (nx, ny, nz) in enumerate(zip(nx_ds, ny_ds, nz_ds)):
        length = sqrt(nx * nx + ny * ny + nz * nz)
        # 8-bit UNORM cannot represent exact 0.0 (128 is +1/255), so opposing tangent normals
        # leave ~0.0055 quantization noise; snap near-zero averages back to neutral (0, 0, 1).
        if length > 0.02:
            inv = 127.5 / length
            na = int(round(nx * inv + 127.5))
            ng = int(round(ny * inv + 127.5))
            na = 0 if na < 0 else (255 if na > 255 else na)
            ng = 0 if ng < 0 else (255 if ng > 255 else ng)
        else:
            na = ng = 128
        off = i * 4
        out[off + 1] = ng
        out[off + 2] = ng
        out[off + 3] = na
    return bytes(out)


def _resize_straight_rgba(img, out_w, out_h):
    from PIL import Image
    # Pillow's RGBA resize internally premultiplies via RGBa, zeroing RGB where alpha == 0.
    rgb = img.convert('RGB').resize((out_w, out_h), Image.Resampling.LANCZOS)
    alpha = img.getchannel('A').resize((out_w, out_h), Image.Resampling.BOX)
    rgb.putalpha(alpha)
    return rgb.tobytes()


def _is_black_cutout_alpha(rgba, width, height):
    for grid in (64, 128):
        a0_black = a0_colored = 0
        for off in _sample_grid_offsets(width, height, grid):
            if rgba[off + 3] == 0:
                if rgba[off] <= 2 and rgba[off + 1] <= 2 and rgba[off + 2] <= 2:
                    a0_black += 1
                else:
                    a0_colored += 1
        total = a0_black + a0_colored
        if grid == 128 or (total >= 64 and min(a0_black, a0_colored) * 4 <= max(a0_black, a0_colored)):
            return a0_black > a0_colored
    return False


def _downsample_cutout_rgba(img, out_w, out_h):
    from PIL import Image, ImageFilter
    premul = img.convert('RGBa').resize((out_w, out_h), Image.Resampling.LANCZOS)
    out = premul.convert('RGBA')
    blurred = premul.filter(ImageFilter.BoxBlur(1))
    dst = bytearray(out.tobytes())
    src = blurred.tobytes()
    for off in range(0, len(dst), 4):
        if dst[off + 3] != 0:
            continue
        ba = src[off + 3]
        if ba > 0:
            r = src[off] * 255 // ba
            g = src[off + 1] * 255 // ba
            b = src[off + 2] * 255 // ba
            dst[off] = 255 if r > 255 else r
            dst[off + 1] = 255 if g > 255 else g
            dst[off + 2] = 255 if b > 255 else b
    return bytes(dst)


def _downsample_rgba(rgba, width, height, mode):
    out_w, out_h = max(1, width // 2), max(1, height // 2)
    if mode == 'normal_dxt5nm':
        resized = _downsample_dxt5nm(rgba, width, height, out_w, out_h)
        return None if resized is None else (resized, out_w, out_h)
    from PIL import Image
    img = Image.frombytes('RGBA', (width, height), rgba)
    if mode == 'color_card':
        # PremiumCard stores distortion strength in _MainTex.a independently of RGB art.
        return _resize_straight_rgba(img, out_w, out_h), out_w, out_h
    a_bytes = rgba[3::4]
    if min(a_bytes) == 255:
        return img.resize((out_w, out_h), Image.Resampling.LANCZOS).tobytes(), out_w, out_h
    # Distinguish artist-dilated straight alpha from black-background cutout alpha.
    if _is_black_cutout_alpha(rgba, width, height):
        return _downsample_cutout_rgba(img, out_w, out_h), out_w, out_h
    return _resize_straight_rgba(img, out_w, out_h), out_w, out_h


def _decode_mip(fmt, data, width, height, level, offset):
    import struct
    import texture2ddecoder
    if fmt in (3, 4):
        size = width * height * fmt
        raw = data[offset:offset + size]
        if len(raw) != size:
            raise ValueError(f'incomplete mip {level}')
        if fmt == 4:
            return raw, offset + size
        rgba = bytearray(width * height * 4)
        rgba[0::4] = raw[0::3]
        rgba[1::4] = raw[1::3]
        rgba[2::4] = raw[2::3]
        rgba[3::4] = b'\xff' * (width * height)
        return bytes(rgba), offset + size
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
    return bytes(rgba), offset + size


@lru_cache(None)
def encoder(block, srgb):
    import astc_encoder as astc
    # Arm astcenc -cs / -cl, one thread per worker. Reuse the search tables across mips.
    profile = astc.ASTCProfile.LDR_SRGB if srgb else astc.ASTCProfile.LDR
    config = astc.ASTCConfig(profile, block, block, quality=astc.ASTCQualityPreset.FAST)
    return astc.ASTCContext(config, threads=1)


def encode(texture, data, block):
    import astc_encoder as astc

    width, height = texture.m_Width, texture.m_Height
    if min(width, height, texture.m_MipCount) < 1:
        raise ValueError('empty dimensions or mip chain')
    context = encoder(block, texture.m_ColorSpace == 1)
    fmt = texture.m_TextureFormat
    offset = 0
    result = bytearray()
    for level in range(texture.m_MipCount):
        # Unity stores rows bottom-up. Pass them straight through, including straight alpha.
        rgba, offset = _decode_mip(fmt, data, width, height, level, offset)
        image = astc.ASTCImage(astc.ASTCType.U8, width, height, data=rgba)
        encoded = context.compress(image, astc.ASTCSwizzle())
        if len(encoded) != blocks(width, height, block) * 16:
            raise ValueError(f'invalid encoded mip {level}')
        result.extend(encoded)
        width, height = max(1, width // 2), max(1, height // 2)
    if fmt not in (28, 29) and offset != len(data):
        raise ValueError('unexpected source mip layout')
    return bytes(result)


def encode_downsampled(texture, data, name, mode):
    import astc_encoder as astc

    width, height = texture.m_Width, texture.m_Height
    if min(width, height) < 2 or texture.m_MipCount != 1:
        raise ValueError('downsample requires single-mip texture >= 2x2')
    fmt = texture.m_TextureFormat
    rgba, offset = _decode_mip(fmt, data, width, height, 0, 0)
    if fmt not in (28, 29) and offset != len(data):
        raise ValueError('unexpected source mip layout')
    resized = _downsample_rgba(rgba, width, height, mode)
    if resized is None:
        return None
    out_rgba, out_w, out_h = resized
    tier = policy(texture, name, width=out_w, height=out_h, downsample=mode)
    block, texture_format = ASTC_TIERS[tier]
    context = encoder(block, texture.m_ColorSpace == 1)
    image = astc.ASTCImage(astc.ASTCType.U8, out_w, out_h, data=out_rgba)
    encoded = context.compress(image, astc.ASTCSwizzle())
    if len(encoded) != expected_astc_size(out_w, out_h, 1, block):
        raise ValueError('invalid downsampled ASTC length')
    return bytes(encoded), tier, texture_format, out_w, out_h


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


def _resolve_ptr_target(ptr, assets_file, local_files):
    file_id = getattr(ptr, 'file_id', 0)
    if file_id == 0:
        return assets_file, True
    externals = getattr(assets_file, 'externals', None)
    if not externals:
        return None, False
    if 1 <= file_id <= len(externals):
        ext = externals[file_id - 1]
        ref_name = Path(getattr(ext, 'path', '') or getattr(ext, 'name', '')).name.lower()
        target = local_files.get(ref_name)
        if target is not None:
            return target, True
        if ref_name:
            return None, True
    return None, False


def _record_sprite_refs(render_data, assets_file, local_files, sprite_keys, external_sprite_ids):
    if render_data is None:
        return
    ptrs = [getattr(render_data, 'texture', None), getattr(render_data, 'alphaTexture', None)]
    for sec in getattr(render_data, 'secondaryTextures', None) or ():
        ptrs.append(getattr(sec, 'texture', None))
    for ptr in ptrs:
        if ptr is None or not getattr(ptr, 'path_id', 0):
            continue
        target, resolved = _resolve_ptr_target(ptr, assets_file, local_files)
        if target is not None:
            sprite_keys.add((target, ptr.path_id))
        elif not resolved:
            external_sprite_ids.add(ptr.path_id)


def collect_texture_metadata(env):
    local_files = {}
    for obj in env.objects:
        sf = getattr(obj, 'assets_file', None)
        sf_name = getattr(sf, 'name', '')
        if sf is not None and sf_name:
            local_files[Path(sf_name).name.lower()] = sf
    sprite_keys = set()
    external_sprite_ids = set()
    material_slots = defaultdict(set)
    external_material_ids = set()
    atlas_min_sprite_dim = {}
    for obj in env.objects:
        kind = obj.type.name
        if kind == 'Sprite':
            sprite = obj.read()
            _record_sprite_refs(getattr(sprite, 'm_RD', None), obj.assets_file, local_files, sprite_keys, external_sprite_ids)
        elif kind == 'SpriteAtlas':
            atlas = obj.read()
            for _, render_data in getattr(atlas, 'm_RenderDataMap', None) or ():
                _record_sprite_refs(render_data, obj.assets_file, local_files, sprite_keys, external_sprite_ids)
                tex_ptr = getattr(render_data, 'texture', None)
                rect = getattr(render_data, 'textureRect', None)
                if tex_ptr is not None and getattr(tex_ptr, 'path_id', 0) and rect is not None:
                    target, _ = _resolve_ptr_target(tex_ptr, obj.assets_file, local_files)
                    if target is not None:
                        dim = min(float(getattr(rect, 'width', 0.0)), float(getattr(rect, 'height', 0.0)))
                        if dim > 0.0:
                            key = (target, tex_ptr.path_id)
                            prev = atlas_min_sprite_dim.get(key)
                            if prev is None or dim < prev:
                                atlas_min_sprite_dim[key] = dim
        elif kind == 'Material':
            material = obj.read()
            saved = getattr(material, 'm_SavedProperties', None)
            if saved is None:
                continue
            for prop, tex_env in getattr(saved, 'm_TexEnvs', None) or ():
                ptr = getattr(tex_env, 'm_Texture', None)
                if ptr is None or not getattr(ptr, 'path_id', 0):
                    continue
                target, resolved = _resolve_ptr_target(ptr, obj.assets_file, local_files)
                if target is not None:
                    material_slots[(target, ptr.path_id)].add(prop)
                elif not resolved:
                    external_material_ids.add(ptr.path_id)
    return sprite_keys, external_sprite_ids, material_slots, external_material_ids, atlas_min_sprite_dim


def convert(texture, data, name, counts, *, is_sprite=False, material_slots=(), min_sprite_dim=None):
    import astc_encoder as astc

    mode = downsample_mode(texture, name, is_sprite=is_sprite, material_slots=material_slots)
    if mode is not None:
        try:
            downsampled = encode_downsampled(texture, data, name, mode)
        except (ValueError, OSError, RuntimeError, astc.ASTCError) as error:
            print(f'Keeping {name}/{texture.m_Name}: {error}', flush=True)
            counts['failed'] += 1
            return data
        if downsampled is not None:
            encoded, tier, texture_format, out_w, out_h = downsampled
            texture.m_Width = out_w
            texture.m_Height = out_h
            texture.m_TextureFormat = texture_format
            texture.m_CompleteImageSize = len(encoded)
            counts[tier] += 1
            counts['downsampled'] += 1
            return encoded

    tier = policy(texture, name, min_sprite_dim=min_sprite_dim)
    if tier in ASTC_TIERS:
        block, texture_format = ASTC_TIERS[tier]
        try:
            encoded = encode(texture, data, block)
            if len(encoded) != expected_astc_size(texture.m_Width, texture.m_Height, texture.m_MipCount, block):
                raise ValueError('invalid encoded ASTC length')
        except (ValueError, OSError, RuntimeError, astc.ASTCError) as error:
            print(f'Keeping {name}/{texture.m_Name}: {error}', flush=True)
            tier = 'failed'
        else:
            texture.m_TextureFormat = texture_format
            texture.m_CompleteImageSize = len(encoded)
            data = encoded
    counts[tier] += 1
    return data


def _texture_context(asset, sprite_keys, external_sprite_ids, material_slots, external_material_ids, atlas_min_sprite_dim):
    reader = asset.object_reader
    key = (reader.assets_file, reader.path_id)
    is_sprite = key in sprite_keys or reader.path_id in external_sprite_ids
    slots = () if reader.path_id in external_material_ids else material_slots.get(key, ())
    return is_sprite, slots, atlas_min_sprite_dim.get(key)


def collect_streams(source, env, counts, metadata):
    sprite_keys, external_sprite_ids, material_slots, external_material_ids, atlas_min_sprite_dim = metadata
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
            is_sprite, slots, min_sprite_dim = _texture_context(
                asset, sprite_keys, external_sprite_ids, material_slots, external_material_ids, atlas_min_sprite_dim
            )
            data = convert(
                asset, asset.image_data, source.name, counts,
                is_sprite=is_sprite, material_slots=slots, min_sprite_dim=min_sprite_dim,
            )
            if data is not asset.image_data:
                asset.image_data = data
                asset.save()

    return streams


def repack(source, env, output, counts):
    bundle = source.suffix == '.bundle'
    metadata = collect_texture_metadata(env)
    sprite_keys, external_sprite_ids, material_slots, external_material_ids, atlas_min_sprite_dim = metadata
    for name, assets in collect_streams(source, env, counts, metadata).items():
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
                is_sprite, slots, min_sprite_dim = _texture_context(
                    asset, sprite_keys, external_sprite_ids, material_slots, external_material_ids, atlas_min_sprite_dim
                )
                data = convert(
                    asset, data, source.name, counts,
                    is_sprite=is_sprite, material_slots=slots, min_sprite_dim=min_sprite_dim,
                )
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


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('data', type=Path)
    parser.add_argument('--no-astc', action='store_true')
    parser.add_argument('--keep-trailers', action='store_true')
    args = parser.parse_args()
    try:
        workers = parse_workers()
    except ValueError as error:
        parser.error(str(error))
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
    with ProcessPoolExecutor(max_workers=workers) as pool:
        for hit, stats in pool.map(process, files):
            hits += hit
            counts.update(stats)
    print(f'Optimized {len(files)} files in {time.monotonic() - start:.2f}s, {hits} cached: {dict(counts)}')


if __name__ == '__main__':
    main()
