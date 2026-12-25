"""Static ARM64 Mono modules for the staged Managed directory."""
from concurrent.futures import ThreadPoolExecutor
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

from assembly_refs import assembly_refs

ROOT = Path(__file__).resolve().parents[1]
CACHE = Path.home() / '.cache/bpp-ios/aot-v1'
HOT = """
mscorlib System System.Core System.Xml System.Net.Http System.Runtime.Serialization
System.Memory System.Buffers System.Numerics.Vectors System.Text.Json
Newtonsoft.Json MessagePack MessagePack.Annotations
UnityEngine.UIModule UnityEngine.AssetBundleModule UnityEngine.UnityWebRequestModule
Unity.Mathematics BazaarGameShared BazaarBattleService
Bazaar.Sdk.Infra.Json Cysharp.Threading.Tasks UniTask ZString
BazaarPlusPlus.Core BazaarPlusPlus.ModApi
TheBazaarRuntime BazaarGameClient Bazaar.Sdk Bazaar.Sdk.Unity Unity.Cinemachine
UnityEngine.UI Unity.TextMeshPro Unity.InputSystem Unity.RenderPipelines.Core.Runtime
Unity.RenderPipelines.Universal.Runtime Unity.Addressables Unity.ResourceManager FMODUnity DOTween
UnityEngine.AnimationModule UnityEngine.PhysicsModule UnityEngine.TextRenderingModule UnityEngine.IMGUIModule
""".split()
INTERPRETED = {'BazaarPlusPlus'}
INFRA = ('0Harmony', 'Harmony', 'MonoMod', 'Mono.Cecil', 'BepInEx')
FLAGS = 'full,interp,deterministic,asmonly,static,mtriple=arm64-ios,nopagetrampolines'
POOLS = (',ntrampolines=32768,nrgctx-trampolines=131072,nimt-trampolines=32768'
         ',nunbox-arbitrary-trampolines=16384,ngsharedvt-trampolines=8192')


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def module_inputs(managed):
    if not (managed / 'mscorlib.dll').is_file():
        raise ValueError('Missing mscorlib.dll')
    # AOT objects embed dependency MVIDs, including those of interpreted DLLs.
    files = {p.stem: p for p in managed.glob('*.dll') if p.is_file()}
    hashes = {}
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
                references[name] = assembly_refs(data)
            closure[name] = hashes[name]
            pending.extend(references[name])
        return hashlib.sha256(json.dumps(closure, sort_keys=True).encode()).hexdigest(), frozenset(closure)

    return {name: fingerprint(name) for name in HOT
            if name not in INTERPRETED and not name.startswith(INFRA)
            and name in files}


def selected(managed):
    return {name: digest for name, (digest, _) in module_inputs(managed).items()}


def symbol(name):
    return 'mono_aot_module_' + re.sub(r'[^A-Za-z0-9_]', '_', name) + '_info'


def registration(names):
    lines = ['#include <mono/jit/jit.h>', 'int bpp_register_aot_modules(void) {']
    for name in names:
        lines += [f'    extern void *{symbol(name)};',
                  f'    mono_aot_register_module((void **){symbol(name)});']
    return '\n'.join([*lines, f'    return {len(names)};', '}', ''])


def exclusions(managed):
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


def receipt(managed, data=None):
    if data is None:
        data = exclusions(managed)
    return {'modules': selected(managed), 'exclusionsSha256': hashlib.sha256(data).hexdigest(),
            'excludedMethods': len(data.splitlines())}


def cache_key(name, dll, compiler, flags, target, sdk, script, exclusion_hash):
    inputs = [name, dll, compiler, flags, target, sdk, script, exclusion_hash]
    return hashlib.sha256(json.dumps(inputs).encode()).hexdigest()


def build(kind, managed, compiler, sdk, target):
    start = time.monotonic()
    out = ROOT / f'build/aot-{kind}'
    out.mkdir(parents=True, exist_ok=True)
    CACHE.mkdir(parents=True, exist_ok=True)
    modules = module_inputs(managed)
    exclude = out / 'harmony-aot-exclude.txt'
    exclude.write_bytes(exclusions(managed))
    targets = exclude.read_text().splitlines()
    host = digest(compiler)
    script = digest(Path(__file__)) + digest(ROOT / 'runtime/mono/build-aot.sh')
    sdk_path = subprocess.check_output(['xcrun', '--sdk', sdk, '--show-sdk-path'], text=True).strip()
    clang = ['xcrun', '--sdk', sdk, 'clang', '-target', target, '-isysroot', sdk_path, '-c']

    def compile_one(name):
        flags = FLAGS + (POOLS if name == 'mscorlib' else '')
        # Inlining can reach transitive dependencies, including interpreted assemblies.
        fingerprint, closure = modules[name]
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


if __name__ == '__main__':
    build(sys.argv[1], Path(sys.argv[2]), Path(sys.argv[3]), *sys.argv[4:])
