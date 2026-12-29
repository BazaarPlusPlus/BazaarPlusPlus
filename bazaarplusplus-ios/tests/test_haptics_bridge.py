import pathlib
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[1]


class HapticsBridgeTests(unittest.TestCase):
    def test_haptics_shim_is_built_and_audited(self):
        src = (ROOT / 'runtime/bridge/haptics_ios.m').read_text()
        self.assertIn('#import <CoreHaptics/CoreHaptics.h>', src)
        self.assertIn('CHHapticEngine', src)
        self.assertIn('playsHapticsOnly = YES', src)
        self.assertIn('void bpp_ios_haptic(int cue)', src)
        self.assertIn('void bpp_ios_haptic_prepare(int cue)', src)
        self.assertIn('__attribute__((visibility("default"), used))', src)
        self.assertIn('UIImpactFeedbackGenerator', src)
        self.assertIn('UINotificationFeedbackGenerator', src)

        build_static = (ROOT / 'runtime/build-static.sh').read_text()
        self.assertIn('runtime/bridge/haptics_ios.m', build_static)

        build_py = (ROOT / 'tools/build.py').read_text()
        self.assertIn("'CoreHaptics'", build_py)

        audit = (ROOT / 'tools/audit-device.py').read_text()
        self.assertIn("'_bpp_ios_haptic'", audit)
        self.assertIn("'_bpp_ios_haptic_prepare'", audit)


if __name__ == '__main__':
    unittest.main()
