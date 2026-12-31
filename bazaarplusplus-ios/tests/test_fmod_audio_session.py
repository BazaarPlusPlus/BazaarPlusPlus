import shutil
import subprocess
import tempfile
import unittest
from pathlib import Path

FMOD = Path(__file__).resolve().parents[1] / 'middleware/fmod'


class FmodAudioSessionTests(unittest.TestCase):
    def test_session_policy(self):
        compiler = shutil.which('clang++') or shutil.which('c++') or shutil.which('g++')
        self.assertIsNotNone(compiler, 'a C++14 compiler is required')
        source = """
#include "audio_session_policy.h"
#include <cassert>
#include <initializer_list>

using namespace bpp;

int main() {
    // Each row lists the expected action for a running and a suspended mixer.
    using A = MixerAction;
    struct Row { bool background, interrupted, paused, active; A running, suspended; };
    const Row rows[] = {
        {0, 0, 0, 1, A::None,    A::Resume},
        {0, 0, 1, 0, A::Suspend, A::None},
        {0, 1, 0, 0, A::Suspend, A::None},
        {0, 1, 1, 0, A::Suspend, A::None},
        {1, 0, 0, 0, A::Suspend, A::None},
        {1, 0, 1, 0, A::Suspend, A::None},
        {1, 1, 0, 0, A::Suspend, A::None},
        {1, 1, 1, 0, A::Suspend, A::None},
    };
    for (auto r : rows) {
        assert(shouldSessionBeActive(r.background, r.interrupted, !r.paused) == r.active);
        assert(decideMixerAction({r.background, r.interrupted, r.paused, false}) == r.running);
        assert(decideMixerAction({r.background, r.interrupted, r.paused, true}) == r.suspended);
    }

    using C = AudioCategory;
    struct Config { C category; bool mix, repair; };
    const Config configs[] = {
        {C::Ambient, false, true},     {C::Ambient, true, true},
        {C::SoloAmbient, false, true}, {C::SoloAmbient, true, true},
        {C::Other, false, true},       {C::Other, true, true},
        {C::Playback, false, true},    {C::Playback, true, false},
    };
    for (auto c : configs) {
        assert(needsPlaybackCategory(c.category, c.mix) == c.repair);
        for (bool suspended : {false, true}) {
            for (bool active : {false, true}) {
                assert(shouldReconcileOnRouteChange(true, c.category, c.mix, suspended, active) == c.repair);
            }
            assert(!shouldReconcileOnRouteChange(false, c.category, c.mix, suspended, false));
            assert(shouldReconcileOnRouteChange(false, c.category, c.mix, suspended, true)
                   == (c.repair ? true : suspended));
        }
    }
}
"""
        with tempfile.TemporaryDirectory() as directory:
            binary = Path(directory) / 'session'
            subprocess.run([compiler, '-std=c++14', '-I', FMOD, '-x', 'c++', '-', '-o', binary],
                           input=source, text=True, check=True)
            subprocess.run([binary], check=True, cwd=directory)

    @unittest.skipUnless(shutil.which('xcrun'), 'requires Xcode')
    def test_fmod_bridge_compiles(self):
        for sdk, minimum in [('iphoneos', '-mios-version-min=16.0'),
                             ('iphonesimulator', '-mios-simulator-version-min=16.0')]:
            with self.subTest(sdk=sdk):
                subprocess.run(['xcrun', '--sdk', sdk, 'clang++', '-std=c++14', '-fobjc-arc',
                                minimum, '-fsyntax-only', '-Werror', '-Werror=unguarded-availability-new',
                                FMOD / 'fmod_static.mm'], check=True)
