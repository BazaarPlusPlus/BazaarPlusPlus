"""Compile a staged mod fixture against the shipped HarmonyX, without a game install."""
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'tools'))
import mono_aot

VERSION = json.loads((ROOT / 'toolchain.lock.json').read_text())['unity']['version']
MCS = (Path('/Applications/Unity/Hub/Editor') / VERSION /
       'Unity.app/Contents/Resources/Scripting/MonoBleedingEdge/bin/mcs')
CORE = ROOT.parent / 'bazaarplusplus-installer/src-tauri/resources/SourceForBuild/macos/BepInEx/core'


@unittest.skipUnless(MCS.exists(), 'Unity Mono compiler required')
class HarmonyTargetTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.managed = Path(tmp.name)
        for name in json.loads((ROOT / 'tools/mod-core.json').read_text()):
            shutil.copyfile(CORE / name, self.managed / name)
        self.compile('Game', '''
public class Outer {
    public class Nested<T> {
        static Nested() {}
        public Nested() {}
        public int Value { get; set; }
        public void Run(int i) {}
        public void Run(string s) {}
        public void Other() {}
    }
}
''')

    def compile(self, name, source):
        path = self.managed / (name + '.cs')
        path.write_text(source)
        refs = ['-r:0Harmony.dll', '-r:Game.dll'] if name != 'Game' else []
        subprocess.run([MCS, '-target:library', *refs, path.name], cwd=self.managed, check=True)

    def test_merged_attributes_dynamic_targets_and_new_class(self):
        source = '''
using HarmonyLib;
using System.Reflection;
using System.Collections.Generic;
using T = Outer.Nested<int>;
[HarmonyPatch(typeof(T))]
class Properties {
    [HarmonyPatch("Value", MethodType.Getter), HarmonyPrefix] static void Read() {}
    [HarmonyPatch("Value", MethodType.Setter), HarmonyPostfix] static void Write() {}
    [HarmonyPatch(MethodType.StaticConstructor), HarmonyPostfix] static void Init() {}
    [HarmonyPatch(MethodType.Constructor), HarmonyPrefix] static void Create() {}
}
[HarmonyPatch]
class Dynamic {
    [HarmonyTargetMethods] static IEnumerable<MethodBase> Find() {
        yield return typeof(T).GetMethod("Run", new[] {typeof(string)});
        yield return typeof(T).GetMethod("get_Value");
    }
    static void Prefix() {}
}
'''
        self.compile('BazaarPlusPlus', source)
        expected = [f'Game:{0x06000000 + n:08x}' for n in (2, 3, 4, 5, 7)]
        self.assertEqual(mono_aot.exclusions(self.managed).decode().splitlines(), expected)
        self.compile('BazaarPlusPlus', source + '''
[HarmonyPatch] class Added {
    static MethodBase TargetMethod() { return typeof(T).GetMethod("Other"); }
    static void Prefix() {}
}
''')
        self.assertEqual(mono_aot.exclusions(self.managed).decode().splitlines(), expected + ['Game:06000008'])

    def test_unresolved_patch_fails_build(self):
        self.compile('BazaarPlusPlus', '''
using HarmonyLib;
[HarmonyPatch(typeof(Outer), "Missing")] class Broken { static void Prefix() {} }
''')
        with self.assertRaises(subprocess.CalledProcessError):
            mono_aot.exclusions(self.managed)

    def test_method_only_and_optional_target(self):
        self.compile('BazaarPlusPlus', '''
using HarmonyLib;
using System.Reflection;
class MethodOnly {
    [HarmonyPrefix, HarmonyPatch(typeof(Outer.Nested<int>), "Run", typeof(int))]
    static void Prefix() {}
}
[HarmonyPatch] class Absent {
    [HarmonyPrepare] static bool Available() { return false; }
    [HarmonyTargetMethod] static MethodBase Find() { return null; }
    static void Prefix() {}
}
''')
        self.assertEqual(mono_aot.exclusions(self.managed), b'Game:06000006\n')


class MonoPatchTests(unittest.TestCase):
    def test_exclusion_guards(self):
        mini = ROOT / 'third_party/mono/mono/mini'
        if not mini.exists():
            self.skipTest('requires bootstrapped Mono')
        compiler = (mini / 'aot-compiler.c').read_text()
        for function, argument in [('compile_method', 'method'), ('is_direct_callable', 'patch_info->data.method'),
                                   ('mono_aot_can_enter_interp', 'method')]:
            body = compiler.split('\n' + function + ' (', 1)[1].split('\n}', 1)[0]
            self.assertIn('mono_aot_method_excluded (' + argument + ')', body)
        self.assertIn('g_assert (!acfg->cfgs [i])', compiler)
        inline = (mini / 'method-to-ir.c').read_text().split('\nmono_method_check_inlining (', 1)[1]
        self.assertIn('mono_aot_method_excluded (method)', inline.split('\n}', 1)[0])
        entry = (mini / 'interp/interp.c').read_text().split('\ninterp_create_method_pointer (', 1)[1]
        self.assertIn('!imethod->redirect', entry.split('mono_interp_transform_method', 1)[0])

    def test_host_excludes_inline_virtual_delegate_and_generic_bodies(self):
        library = ROOT / 'build/mono-host-aot-arm64/lib/libmonoboehm-2.0.a'
        if not library.exists() or not MCS.exists():
            self.skipTest('requires host-aot build and Unity Mono')
        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp)
            compiler = work / 'mono-aot'
            subprocess.run(['xcrun', '--sdk', 'macosx', 'clang', '-target', 'arm64-apple-macos11.0',
                            ROOT / 'runtime/mono/aot-host/main.c', f'-Wl,-force_load,{library}',
                            '-framework', 'CoreFoundation', '-framework', 'Foundation', '-framework', 'Security',
                            '-framework', 'GSS', '-lz', '-liconv', '-lc++', '-lobjc', '-Wl,-export_dynamic',
                            '-o', compiler], check=True)
            (work / 'Sample.cs').write_text("""using System;
using System.Runtime.CompilerServices;
public interface I { int V(); }
public class Sample : I {
 [MethodImpl(MethodImplOptions.AggressiveInlining)] public static int Tiny(){return 42;}
 public static int Use(){return Tiny()+2;}
 public virtual int V(){return 3;}
 public static int Via(I x){return x.V();}
 public static Func<int> Pointer(){return Tiny;}
 public static T Generic<T>(T x){return x;}
 public static int Ref(){return Generic<int>(3);}
}
""")
            subprocess.run([MCS, '-target:library', 'Sample.cs'], cwd=work, check=True)
            exclude = work / 'exclude.txt'
            command = [compiler, f'--aot={mono_aot.FLAGS},outfile=Sample.s', 'Sample.dll']
            env = dict(os.environ, MONO_PATH=str(MCS.parent.parent / 'lib/mono/4.5'),
                       MONO_AOT_EXCLUDE_FILE=str(exclude))
            missing = subprocess.run(command, env=env, cwd=work, text=True, capture_output=True)
            self.assertNotEqual(missing.returncode, 0)
            self.assertIn('Cannot open MONO_AOT_EXCLUDE_FILE', missing.stderr)
            exclude.write_text('Sample:06000003\nSample:06000005\nSample:06000008\n')
            result = subprocess.run(command, env=env, cwd=work, text=True, check=True,
                                    stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
            self.assertIn('Excluded 3 methods from AOT', result.stdout)
            asm = (work / 'Sample.s').read_text()
            self.assertNotRegex(asm, r'(?m)^Sample_(Tiny:|V:|Generic_)')
            self.assertRegex(asm, r'(?m)^Sample_Use:\n(?:\.word .*\n)*bl _p_')
            self.assertIn('plt_Sample_Tiny:', asm)
            self.assertIn('plt_Sample_Generic_int_int:', asm)
