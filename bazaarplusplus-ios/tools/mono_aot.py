"""Static ARM64 Mono modules for the staged Managed directory."""
from concurrent.futures import ThreadPoolExecutor
import argparse
import errno
import hashlib
import json
import os
import re
from pathlib import Path
import subprocess
import sys
import tempfile
import time

from assembly_refs import assembly_metadata

ROOT = Path(__file__).resolve().parents[1]
CACHE = Path.home() / '.cache/bpp-ios/aot-v1'
HOT = """
mscorlib System System.Core System.Xml System.Net.Http System.Runtime.Serialization
System.Memory System.Buffers System.Numerics.Vectors System.Text.Json
Newtonsoft.Json MessagePack MessagePack.Annotations
UnityEngine.CoreModule UnityEngine.AudioModule Unity.Collections
UnityEngine.UIModule UnityEngine.AssetBundleModule UnityEngine.UnityWebRequestModule
Unity.Mathematics BazaarGameShared BazaarBattleService
Bazaar.Sdk.Infra.Json Cysharp.Threading.Tasks UniTask ZString
BazaarPlusPlus.Core BazaarPlusPlus.ModApi BazaarPlusPlus.Storage Microsoft.Data.Sqlite
SQLitePCLRaw.core SQLitePCLRaw.batteries_v2 SQLitePCLRaw.provider.e_sqlite3 Mono.Cecil MonoMod.Utils
TheBazaarRuntime BazaarGameClient Bazaar.Sdk Bazaar.Sdk.Unity Unity.Cinemachine
UnityEngine.UI Unity.TextMeshPro Unity.InputSystem Unity.RenderPipelines.Core.Runtime
Unity.RenderPipelines.Universal.Runtime Unity.Addressables Unity.ResourceManager FMODUnity DOTween
UnityEngine.AnimationModule UnityEngine.PhysicsModule UnityEngine.TextRenderingModule UnityEngine.IMGUIModule
UnityEngine.InputLegacyModule
Unity.2D.Animation.Runtime Unity.2D.Common.Runtime
spine-csharp spine-unity spine-timeline
UnityEngine.ParticleSystemModule UnityEngine.DirectorModule Unity.Timeline
LeTai.TrueShadow Assembly-CSharp
""".split()
MOD_MODULES = ('BazaarPlusPlus', 'BazaarPlusPlus.Ios.Helper')
MOD_ONLY = {'BazaarPlusPlus.Core', 'BazaarPlusPlus.ModApi', 'BazaarPlusPlus.Storage',
            'Microsoft.Data.Sqlite', 'SQLitePCLRaw.core', 'SQLitePCLRaw.batteries_v2',
            'SQLitePCLRaw.provider.e_sqlite3', 'Mono.Cecil', 'MonoMod.Utils'}
INTERPRETED = {'SixLabors.ImageSharp'}
INFRA = ('0Harmony', 'Harmony', 'MonoMod', 'Mono.Cecil', 'BepInEx')
AOT_INFRA = {'Mono.Cecil', 'MonoMod.Utils'}
# MethodDef tokens for Unity 6000.3.27f2 and the staged game/mod dependencies.
COMPILER_EXCLUDES = {
    'MonoMod.Utils:0600056d': 'MonoMod.Utils.PlatformDetection::GetMachineNamePosix',
    'Unity.Collections:060000b3': 'Unity.Collections.AllocatorManager/StackAllocator/Try_000000A9$BurstDirectCall::Invoke',
    'Unity.Collections:060000c9': 'Unity.Collections.AllocatorManager/SlabAllocator/Try_000000B7$BurstDirectCall::Invoke',
    'Unity.Collections:060000fe': 'Unity.Collections.AutoFreeAllocator/Try_000000E1$BurstDirectCall::Invoke',
    'Unity.Collections:06000a1d': 'Unity.Collections.RewindableAllocator/Try_000009EE$BurstDirectCall::Invoke',
    'Unity.Collections:06000acf': 'Unity.Collections.xxHash3/Hash64Long_00000A79$BurstDirectCall::Invoke',
    'Unity.Collections:06000ad6': 'Unity.Collections.xxHash3/Hash128Long_00000A80$BurstDirectCall::Invoke',
    'UnityEngine.AudioModule:0600035f': 'UnityEngine.Audio.ProcessorHeader::InvokeProcessor',
    'UnityEngine.CoreModule:06000464': 'Unity.Collections.LowLevel.Unsafe.UnsafeUtility::EnumEquals',
    'UnityEngine.CoreModule:06002bd8': 'UnityEngine.Bindings.OutArray`1/BindingsMarshaller::ConvertToUnmanaged',
    'UnityEngine.CoreModule:06002bdc': 'UnityEngine.Bindings.OutArray2D`1/BindingsMarshaller::ConvertToUnmanaged',
    'UnityEngine.CoreModule:06002be0': 'UnityEngine.Bindings.OutArray3D`1/BindingsMarshaller::ConvertToUnmanaged',
    'UnityEngine.CoreModule:06002be2': 'UnityEngine.Bindings.CreateAndFillCalbacks::CreateAndCallbackPinned1',
    'UnityEngine.CoreModule:06002be3': 'UnityEngine.Bindings.CreateAndFillCalbacks::CreateAndCallbackPinned2',
    'UnityEngine.CoreModule:06002be4': 'UnityEngine.Bindings.CreateAndFillCalbacks::CreateAndCallbackPinned3',
    'Unity.2D.Animation.Runtime:0600002e': 'UnityEngine.U2D.Animation.SkinDeformBatchedJob/CopyBuffer_00000025$BurstDirectCall::Invoke',
    'Unity.2D.Animation.Runtime:0600009b': 'UnityEngine.U2D.Animation.MeshUtilities/GenerateUTessOutline_00000084$BurstDirectCall::Invoke',
    'Unity.2D.Animation.Runtime:060000a2': 'UnityEngine.U2D.Animation.MeshUtilities/GetOutlineEdgesFallback_00000085$BurstDirectCall::Invoke',
    'Unity.2D.Animation.Runtime:060000a9': 'UnityEngine.U2D.Animation.MeshUtilities/AddToEdgeMap_00000086$BurstDirectCall::Invoke',
    'Unity.2D.Animation.Runtime:060000b0': 'UnityEngine.U2D.Animation.MeshUtilities/SortEdges_00000087$BurstDirectCall::Invoke',
    'Unity.2D.Animation.Runtime:060001dd': 'UnityEngine.U2D.Animation.BurstedSpriteSkinUtilities/ValidateBoneWeights_000001AB$BurstDirectCall::Invoke',
    'Unity.2D.Animation.Runtime:060001e4': 'UnityEngine.U2D.Animation.BurstedSpriteSkinUtilities/SetVertexPositionFromByteBuffer_000001AC$BurstDirectCall::Invoke',
}
FLAGS = 'full,interp,deterministic,asmonly,static,mtriple=arm64-ios,nopagetrampolines'
POOLS = (',ntrampolines=131072,nrgctx-trampolines=131072,nimt-trampolines=32768'
         ',nunbox-arbitrary-trampolines=16384,ngsharedvt-trampolines=8192')


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def module_inputs(managed, aot_mod=False):
    # AOT objects embed dependency MVIDs, including those of interpreted DLLs.
    files = {p.stem: p for p in managed.glob('*.dll') if p.is_file()}
    if 'mscorlib' not in files:
        raise ValueError('Missing mscorlib.dll')
    missing = set(HOT) - files.keys()
    if 'BazaarPlusPlus' not in files:
        missing -= MOD_ONLY
    if missing:
        dlls = ', '.join(name + '.dll' for name in sorted(missing))
        print(f'warning: missing HOT assemblies in {managed}: {dlls}', file=sys.stderr)
    hashes = {}
    mvids = {}
    references = {}

    def fingerprint(root):
        pending = [root]
        closure = {}
        while pending:
            name = pending.pop()
            if name in closure or name not in files:
                continue
            if name not in hashes:
                data = files[name].read_bytes()
                hashes[name] = hashlib.sha256(data).hexdigest()
                mvids[name], references[name] = assembly_metadata(data)
            closure[name] = hashes[name]
            pending.extend(references[name])
        fingerprint_hash = hashlib.sha256(json.dumps(closure, sort_keys=True).encode()).hexdigest()
        return fingerprint_hash, frozenset(closure), mvids[root]

    return {name: fingerprint(name) for name in [*HOT, *MOD_MODULES]
            if (aot_mod or name not in MOD_MODULES)
            and name not in INTERPRETED and (name in AOT_INFRA or not name.startswith(INFRA))
            and name in files}


def selected(managed, aot_mod=False):
    return {name: digest for name, (digest, _, _) in module_inputs(managed, aot_mod).items()}


def symbol(name):
    return 'mono_aot_module_' + re.sub(r'[^A-Za-z0-9_]', '_', name) + '_info'


def registration(names):
    lines = ['#include <mono/jit/jit.h>', 'int bpp_register_aot_modules(void) {']
    for name in names:
        lines += [f'    extern void *{symbol(name)};',
                  f'    mono_aot_register_module((void **){symbol(name)});']
    return '\n'.join([*lines, f'    return {len(names)};', '}', ''])


def harmony_exclusions(managed):
    mod = managed / 'BazaarPlusPlus.dll'
    if not mod.is_file():
        return b''
    version = json.loads((ROOT / 'toolchain.lock.json').read_text())['unity']['version']
    mono = (Path('/Applications/Unity/Hub/Editor') / version /
            'Unity.app/Contents/Resources/Scripting/MonoBleedingEdge/bin')
    with tempfile.TemporaryDirectory() as tmp:
        exe = Path(tmp) / 'HarmonyTargets.exe'
        output = Path(tmp) / 'targets'
        subprocess.run([mono / 'mcs', f'-r:{managed / "0Harmony.dll"}', f'-out:{exe}',
                        ROOT / 'tools/HarmonyTargets.cs'], check=True)
        subprocess.run([mono / 'mono', exe, mod, output], check=True,
                       env=dict(os.environ, MONO_PATH=str(managed.resolve())))
        return output.read_bytes()


def compiler_exclusions(managed):
    return {key: method for key, method in COMPILER_EXCLUDES.items()
            if (managed / (key.split(':')[0] + '.dll')).is_file()}


def exclusions(managed, harmony=None):
    if harmony is None:
        harmony = harmony_exclusions(managed)
    targets = set(harmony.decode().splitlines())
    targets.update(compiler_exclusions(managed))
    return ''.join(line + '\n' for line in sorted(targets)).encode()


def receipt(managed, data=None, aot_mod=False):
    if data is None:
        data = exclusions(managed)
    inputs = module_inputs(managed, aot_mod)
    return {'aotMod': aot_mod,
            'modules': {name: digest for name, (digest, _, _) in inputs.items()},
            'mvids': {name: mvid for name, (_, _, mvid) in inputs.items()},
            'exclusionsSha256': hashlib.sha256(data).hexdigest(),
            'excludedMethods': len(data.splitlines())}


def cache_key(name, dll, compiler, flags, target, sdk, script, exclusion_hash):
    inputs = [name, dll, compiler, flags, target, sdk, script, exclusion_hash]
    return hashlib.sha256(json.dumps(inputs).encode()).hexdigest()


def build(kind, managed, compiler, sdk, target, aot_mod=False):
    start = time.monotonic()
    out = ROOT / f'build/aot-{kind}'
    out.mkdir(parents=True, exist_ok=True)
    CACHE.mkdir(parents=True, exist_ok=True)
    modules = module_inputs(managed, aot_mod)
    harmony = harmony_exclusions(managed)
    (out / 'harmony-aot-exclude.txt').write_bytes(harmony)
    exclude = out / 'aot-exclude.txt'
    exclude.write_bytes(exclusions(managed, harmony))
    targets = exclude.read_text().splitlines()
    host = digest(compiler)
    script = digest(Path(__file__)) + digest(ROOT / 'runtime/mono/build-aot.sh')
    sdk_path = subprocess.check_output(['xcrun', '--sdk', sdk, '--show-sdk-path'], text=True).strip()
    clang = ['xcrun', '--sdk', sdk, 'clang', '-target', target, '-isysroot', sdk_path, '-c']

    def compile_one(name):
        flags = FLAGS + (POOLS if name == 'mscorlib' else '')
        # Inlining can reach transitive dependencies, including interpreted assemblies.
        fingerprint, closure, _ = modules[name]
        relevant = (line for line in targets if line.rsplit(':', 1)[0] in closure)
        exclusion_hash = hashlib.sha256('\n'.join(relevant).encode()).hexdigest()
        entry = CACHE / cache_key(name, fingerprint, host, flags, target, sdk_path, script, exclusion_hash)
        obj = entry / (name + '.o')
        if obj.is_file():
            return obj, True
        with tempfile.TemporaryDirectory(dir=CACHE) as tmp:
            work = Path(tmp)
            asm = work / (name + '.s')
            log_path = out / (name + '.log')
            try:
                with log_path.open('w') as log:
                    subprocess.run([compiler, f'--aot={flags},outfile={asm}', managed / (name + '.dll')],
                                   env=dict(os.environ, MONO_PATH=str(managed),
                                            MONO_AOT_EXCLUDE_FILE=str(exclude)), check=True,
                                   stdout=log, stderr=subprocess.STDOUT)
            except subprocess.CalledProcessError as error:
                tail = '\n'.join(log_path.read_text(errors='replace').splitlines()[-12:])
                raise RuntimeError(f'AOT failed for {name}. See {log_path}\n{tail}') from error
            count = sum(key.startswith(name + ':') for key in targets)
            if f'Excluded {count} methods from AOT' not in log_path.read_text(errors='replace').splitlines():
                raise RuntimeError(f'Expected {count} exclusions for {name}. See {log_path}')
            subprocess.run([*clang, asm, '-o', work / obj.name], check=True)
            asm.unlink()
            try:
                work.rename(entry)
            except OSError as error:
                if error.errno not in (errno.EEXIST, errno.ENOTEMPTY) or not obj.is_file():
                    raise
        return obj, False

    with ThreadPoolExecutor(max_workers=os.cpu_count()) as pool:
        objects, hits = zip(*pool.map(compile_one, modules))
    source = out / 'aot_modules_generated.c'
    source.write_text(registration(modules))
    flavor = 'sim-aot' if kind == 'simulator' else 'device'
    headers = ROOT / f'build/mono-{flavor}-arm64/include/mono-2.0'
    subprocess.run([*clang, '-I', headers, source, '-o', source.with_suffix('.o')], check=True)
    subprocess.run(['xcrun', 'libtool', '-static', '-o', out / 'libbpp_aot.a',
                    source.with_suffix('.o'), *objects], check=True)
    print(f'AOT {kind}: {len(modules)} modules, {sum(hits)} cached, {time.monotonic()-start:.2f}s', flush=True)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('kind', choices=['simulator', 'device'])
    parser.add_argument('managed', type=Path)
    parser.add_argument('compiler', type=Path)
    parser.add_argument('sdk')
    parser.add_argument('target')
    parser.add_argument('--aot-mod', action=argparse.BooleanOptionalAction, default=os.getenv('BPP_IOS_AOT_MOD') == '1')
    build(**vars(parser.parse_args(argv)))


if __name__ == '__main__':
    main()
