import shutil
import subprocess
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
HEADER = ROOT / 'runtime/engine/landscape_layout.h'
CONTROLLER = ROOT / 'runtime/engine/landscape_controller.mm'


class LandscapeLayoutTests(unittest.TestCase):
    @unittest.skipUnless(shutil.which('xcrun'), 'requires Xcode')
    def test_layout_math_all_sequences_and_touch_roundtrip(self):
        source = f'''
#include <cassert>
#include <string>
#include <cmath>
#include "{HEADER}"

static void checkPointRoundtrip(double W, double H, double cw, double ch, int turn) {{
    const double cs = (turn == 0) ? 1.0 : 0.0;
    const double sn = (turn == 1) ? 1.0 : (turn == -1 ? -1.0 : 0.0);
    const double xs[3] = {{0.0, cw * 0.5, cw}};
    const double ys[3] = {{0.0, ch * 0.5, ch}};
    for (double x : xs) {{
        for (double y : ys) {{
            double u = x - cw * 0.5;
            double v = y - ch * 0.5;
            double a = cs * u - sn * v + W * 0.5;
            double b = sn * u + cs * v + H * 0.5;
            assert(a >= -1e-6 && a <= W + 1e-6);
            assert(b >= -1e-6 && b <= H + 1e-6);
            double da = a - W * 0.5;
            double db = b - H * 0.5;
            double rx = cs * da + sn * db + cw * 0.5;
            double ry = -sn * da + cs * db + ch * 0.5;
            assert(std::fabs(rx - x) < 1e-6);
            assert(std::fabs(ry - y) < 1e-6);
        }}
    }}
}}

int main() {{
    const double sizes[3][2] = {{{{2853.0, 2007.0}}, {{2556.0, 1179.0}}, {{2732.0, 2048.0}}}};
    for (const auto& sz : sizes) {{
        double W = sz[0], H = sz[1];
        for (int a = 0; a < 4; ++a) {{
            for (int b = 0; b < 4; ++b) {{
                for (int c = 0; c < 4; ++c) {{
                    for (int d = 0; d < 4; ++d) {{
                        int seq[4] = {{a, b, c, d}};
                        int wideSide = -1;
                        int prevTurn = 0;
                        for (int side : seq) {{
                            double cw = (side % 2 == 1) ? W : H;
                            double ch = (side % 2 == 1) ? H : W;
                            auto l = bpp::computeLandscapeLayout(cw, ch, side, wideSide, prevTurn);
                            assert(l.canvasWidth == W && l.canvasHeight == H);
                            assert(l.lastWideSide == 1 || l.lastWideSide == 3);
                            if (side % 2 == 1) {{
                                assert(l.quarterTurn == 0);
                                assert(l.lastWideSide == side);
                            }} else {{
                                assert(l.quarterTurn == 1 || l.quarterTurn == -1);
                                int net = ((side + l.quarterTurn) % 4 + 4) % 4;
                                assert(net == l.lastWideSide);
                            }}
                            checkPointRoundtrip(cw, ch, l.canvasWidth, l.canvasHeight, l.quarterTurn);
                            wideSide = l.lastWideSide;
                            prevTurn = l.quarterTurn;
                        }}
                    }}
                }}
            }}
        }}
    }}

    // Cold launch in portrait (rot0) and upside-down (rot180) must fill long edge immediately.
    auto cold0 = bpp::computeLandscapeLayout(669.0, 951.0, 0, -1, 0);
    assert(cold0.canvasWidth == 951.0 && cold0.canvasHeight == 669.0);
    assert(cold0.quarterTurn == 1 && cold0.lastWideSide == 1);

    auto cold180 = bpp::computeLandscapeLayout(669.0, 951.0, 2, -1, 0);
    assert(cold180.canvasWidth == 951.0 && cold180.canvasHeight == 669.0);
    assert(cold180.quarterTurn == -1 && cold180.lastWideSide == 1);

    // 180-degree horizontal flip updates lastWideSide cleanly and stays identity.
    auto lr = bpp::computeLandscapeLayout(951.0, 669.0, 1, 1, 0);
    assert(lr.quarterTurn == 0 && lr.lastWideSide == 1);
    auto ll = bpp::computeLandscapeLayout(951.0, 669.0, 3, lr.lastWideSide, lr.quarterTurn);
    assert(ll.quarterTurn == 0 && ll.lastWideSide == 3);
    auto tiltFromLL = bpp::computeLandscapeLayout(669.0, 951.0, 0, ll.lastWideSide, ll.quarterTurn);
    assert(tiltFromLL.quarterTurn == -1 && tiltFromLL.lastWideSide == 3);

    // Only a portrait phone splash outside a rotation should intervene.
    assert(bpp::shouldRequestSplashLandscape(true, true, false));
    assert(!bpp::shouldRequestSplashLandscape(false, true, false));
    assert(!bpp::shouldRequestSplashLandscape(true, false, false));
    assert(!bpp::shouldRequestSplashLandscape(true, true, true));

    // Control Center must not start a lock, freeze a fold, or interrupt a flip.
    using bpp::keepInactiveLandscapeLock;
    for (int side : {{1, 3}}) {{
        assert(keepInactiveLandscapeLock(true, true, 932, 430, side, false));
        assert(!keepInactiveLandscapeLock(false, true, 932, 430, side, false));
        assert(!keepInactiveLandscapeLock(true, false, 932, 430, side, false));
        assert(!keepInactiveLandscapeLock(true, true, 430, 932, side, false));
        assert(!keepInactiveLandscapeLock(true, true, 932, 430, side, true));
    }}
    for (int side : {{-1, 0, 2}}) {{
        assert(!keepInactiveLandscapeLock(true, true, 932, 430, side, false));
    }}

    using bpp::shouldRequestLandscapeSceneGeometry;
    assert(shouldRequestLandscapeSceneGeometry(0, true, false, false, 0));
    assert(shouldRequestLandscapeSceneGeometry(0, true, false, false, 1));
    assert(!shouldRequestLandscapeSceneGeometry(0, true, false, false, 2));
    assert(shouldRequestLandscapeSceneGeometry(2, true, false, false, 0));
    assert(!shouldRequestLandscapeSceneGeometry(0, false, false, false, 0));
    assert(!shouldRequestLandscapeSceneGeometry(0, true, true, false, 0));
    assert(!shouldRequestLandscapeSceneGeometry(0, true, false, true, 0));
    for (int side : {{-1, 1, 3, 4}})
        assert(!shouldRequestLandscapeSceneGeometry(side, true, false, false, 0));

    using bpp::SceneEvent;
    assert(!bpp::resetsPortraitRecovery(SceneEvent::GeometryChanged));
    assert(!bpp::resetsPortraitRecovery(SceneEvent::Started));
    assert(bpp::resetsPortraitRecovery(SceneEvent::EnteringForeground));
    assert(bpp::resetsPortraitRecovery(SceneEvent::BecameActive));
    assert(!bpp::settledInLandscape(320, 1024, 1));
    assert(!bpp::settledInLandscape(1024, 768, 2));
    assert(bpp::settledInLandscape(1024, 768, 3));
    int attempts = 2;
    if (bpp::settledInLandscape(1024, 768, 1)) attempts = 0;
    assert(shouldRequestLandscapeSceneGeometry(0, true, false, false, attempts));

    // CADisplayLink defers surface recreation while resigned and skips paused frames.
    assert(bpp::shouldDeferUnitySurfaceWork(false, true));
    assert(!bpp::shouldDeferUnitySurfaceWork(false, false));
    assert(bpp::shouldSkipCadisplayLinkRepaint(false, true, false));
    assert(bpp::shouldSkipCadisplayLinkRepaint(false, false, true));
    assert(!bpp::shouldSkipCadisplayLinkRepaint(false, false, false));
    assert(!bpp::shouldDeferUnitySurfaceWork(true, true));
    assert(!bpp::shouldSkipCadisplayLinkRepaint(true, true, true));

    std::string trace;
    auto pause = [&] {{ trace += "pause "; }};
    auto finish = [&] {{ trace += "finish "; }};
    auto resign = [&] {{ trace += "resign "; }};
    bpp::resignActive(true, pause, finish, resign);
    assert(trace == "resign ");
    trace.clear();
    bpp::resignActive(false, pause, finish, resign);
    bpp::becomeActive([&] {{ trace += "activate "; }}, [&] {{ trace += "repair "; }},
                      [&] {{ trace += "resume"; }});
    assert(trace == "pause finish resign activate repair resume");

    // Narrow iPad Split View column in landscape orientation still yields wide canvas.
    auto split = bpp::computeLandscapeLayout(320.0, 1024.0, 1, 1, 0);
    assert(split.canvasWidth == 1024.0 && split.canvasHeight == 320.0);
    assert(split.quarterTurn == 1);

    // Scene lock policy: lock only when genuinely wide and not flipping horizontally.
    assert(bpp::shouldLockSceneOrientation(951.0, 669.0, 1, false));
    assert(bpp::shouldLockSceneOrientation(951.0, 669.0, 3, false));
    assert(!bpp::shouldLockSceneOrientation(951.0, 669.0, 1, true));
    assert(!bpp::shouldLockSceneOrientation(669.0, 951.0, 0, false));
    assert(!bpp::shouldLockSceneOrientation(669.0, 951.0, 2, false));
    assert(!bpp::shouldLockSceneOrientation(951.0, 669.0, 0, false));

    // Standard iPhone/iPad (offset = 0): dev=3 -> side=1, dev=4 -> side=3; dev=1/2 -> portrait.
    assert(bpp::calibrateDeviceToSceneOffset(1, 3) == 0);
    assert(bpp::calibrateDeviceToSceneOffset(3, 4) == 0);
    assert(bpp::calibrateDeviceToSceneOffset(0, 1) == 0);
    assert(bpp::horizontalFlipTargetSide(852.0, 393.0, 1, 1, 0) == -1);
    assert(bpp::horizontalFlipTargetSide(852.0, 393.0, 1, 2, 0) == -1);
    assert(bpp::horizontalFlipTargetSide(852.0, 393.0, 1, 5, 0) == -1);
    assert(bpp::horizontalFlipTargetSide(852.0, 393.0, 1, 3, 0) == -1);
    assert(bpp::horizontalFlipTargetSide(852.0, 393.0, 1, 4, 0) == 3);
    assert(bpp::horizontalFlipTargetSide(852.0, 393.0, 3, 3, 0) == 1);

    // iPhone Duo inner display (LCD-1, 270 deg panel offset = 3):
    // wide sides are dev=1 (side=3) and dev=2 (side=1); tall/portrait tilts are dev=3 (side=0) and dev=4 (side=2).
    assert(bpp::calibrateDeviceToSceneOffset(3, 1) == 3);
    assert(bpp::calibrateDeviceToSceneOffset(0, 3) == 3);
    assert(bpp::calibrateDeviceToSceneOffset(1, 2) == 3);
    assert(bpp::calibrateDeviceToSceneOffset(2, 4) == 3);
    assert(bpp::horizontalFlipTargetSide(951.0, 669.0, 3, 3, 3) == -1);  // Duo vertical tilt ignored!
    assert(bpp::horizontalFlipTargetSide(951.0, 669.0, 3, 4, 3) == -1);  // Duo opposite vertical tilt ignored!
    assert(bpp::horizontalFlipTargetSide(951.0, 669.0, 3, 5, 3) == -1);  // flat ignored
    assert(bpp::horizontalFlipTargetSide(951.0, 669.0, 3, 1, 3) == -1);  // same horizontal side
    assert(bpp::horizontalFlipTargetSide(951.0, 669.0, 3, 2, 3) == 1);   // 180 flip wide -> opposite wide!
    assert(bpp::horizontalFlipTargetSide(951.0, 669.0, 1, 1, 3) == 3);   // 180 flip back!
    assert(bpp::horizontalFlipTargetSide(669.0, 951.0, 0, 1, 3) == 3);   // exit tall to wide
    assert(bpp::horizontalFlipTargetSide(669.0, 951.0, 0, 2, 3) == 1);   // exit tall to opposite wide

    // Transition side resolution handles both pre-updated and stale effectiveGeometry.
    assert(bpp::resolveTransitionSceneSide(1, 0, -1, 669.0, 951.0) == 0);
    assert(bpp::resolveTransitionSceneSide(1, 1, -1, 669.0, 951.0) == 0);
    assert(bpp::resolveTransitionSceneSide(1, 1, 2, 951.0, 669.0) == 3);
    assert(bpp::resolveTransitionSceneSide(1, 3, 2, 951.0, 669.0) == 3);
    assert(bpp::resolveTransitionSceneSide(0, 0, 1, 951.0, 669.0) == 1);

    // Adaptive backbuffer pixel budget cap (2.56M px):
    // 1. Small/uncapped displays keep exact nativeScale and ratio == 1.0.
    assert(bpp::computeBackbufferScale(667.0, 375.0, 2.0) == 2.0);
    assert(bpp::computeBackbufferScale(600.0, 400.0, 3.0) == 3.0);
    assert(std::fabs(bpp::computeBackbufferScaleRatio(2.0, 2.0) - 1.0) < 1e-9);

    // 2. High-res displays (Duo, iPad Pro, Pro iPhones, fractional points) stay strictly <= kMaxBackbufferPixels after UnityView rounding.
    const double displays[7][3] = {{
        {{890.0, 626.0, 3.0}},            // Duo inner (2670x1878 native -> capped ~1907x1342)
        {{951.0, 669.0, 3.0}},            // Duo full (2853x2007 native)
        {{1366.0, 1024.0, 2.0}},          // iPad Pro 12.9" (2732x2048 native)
        {{1365.0, 1024.0, 2.0}},          // Near-boundary iPad Pro width
        {{825.0 + 1.0 / 3.0, 708.0, 3.0}},// Fractional point width (CGFloat * float order)
        {{852.0, 393.0, 3.0}},            // iPhone 15 Pro (2556x1179 native)
        {{932.0, 430.0, 3.0}},            // iPhone 15 Pro Max (2796x1290 native)
    }};
    for (const auto& d : displays) {{
        double s = bpp::computeBackbufferScale(d[0], d[1], d[2]);
        assert(s > 0.0 && s < d[2]);
        auto px = bpp::computeBackbufferPixelSize(d[0], d[1], s);
        assert(px.width * px.height <= bpp::kMaxBackbufferPixels);
        assert(px.width * px.height >= bpp::kMaxBackbufferPixels * 0.985);
        // Re-running with the capped scale is idempotent.
        assert(std::fabs(bpp::computeBackbufferScale(d[0], d[1], s) - s) < 1e-9);
        double ratio = bpp::computeBackbufferScaleRatio(s, d[2]);
        assert(ratio > 0.0 && ratio < 1.0);
    }}

    // 3. Invalid inputs fall back cleanly without NaN or zero.
    assert(bpp::computeBackbufferScale(0.0, 626.0, 3.0) == 3.0);
    assert(bpp::computeBackbufferScale(890.0, -1.0, 3.0) == 3.0);
    assert(bpp::computeBackbufferScale(890.0, 626.0, 0.0) == 1.0);
    assert(bpp::computeBackbufferScale(890.0, 626.0, NAN) == 1.0);
    assert(bpp::computeBackbufferScaleRatio(0.0, 3.0) == 1.0);
    assert(bpp::computeBackbufferScaleRatio(4.0, 3.0) == 1.0);
    assert(bpp::computeBackbufferScaleRatio(NAN, 3.0) == 1.0);
    return 0;
}}
'''
        with tempfile.TemporaryDirectory() as tmp:
            cpp = Path(tmp) / 'test_landscape.cpp'
            exe = Path(tmp) / 'test_landscape'
            cpp.write_text(source)
            subprocess.run(['xcrun', 'clang++', '-std=c++17', str(cpp), '-o', str(exe)], check=True)
            subprocess.run([str(exe)], check=True)

    def test_splash_uses_legacy_orientation_before_ios_26(self):
        host = (ROOT / 'app/Host/main.mm').read_text()
        splash = host.split('- (void)sceneDidBecomeActive:', 1)[1].split('- (void)startUnity', 1)[0]
        self.assertRegex(
            splash,
            r'if\s*\(@available\(iOS 26\.0, \*\)\)\s*\{\s*'
            r'orientation = windowScene\.effectiveGeometry\.interfaceOrientation;\s*'
            r'\}\s*else\s*\{[^{}]*orientation = windowScene\.interfaceOrientation;',
        )

    def test_controller_wiring(self):
        src = CONTROLLER.read_text()
        self.assertIn('UISceneActivationStateForegroundActive', src)
        self.assertIn('bpp::resignActive(', src)
        self.assertIn('bpp::becomeActive(', src)
        self.assertIn('requestGeometryUpdateWithPreferences:', src)
        self.assertIn('setNeedsUpdateOfSupportedInterfaceOrientations', src)

    def test_controller_source_registers_unity_subclass(self):
        src = CONTROLLER.read_text()
        self.assertIn('IMPL_APP_CONTROLLER_SUBCLASS(BPPUnityAppController)', src)
        self.assertIn('prefersInterfaceOrientationLocked', src)
        self.assertIn('bpp_ios_backbuffer_scale_ratio', src)
        self.assertIn('setContentScaleFactor:', src)
        self.assertIn('_lastNotifiedPixelSize', src)
        build_py = (ROOT / 'tools/build.py').read_text()
        self.assertIn('landscape_controller.mm', build_py)
        self.assertIn('landscape_layout.h', build_py)
        self.assertIn('_bpp_ios_backbuffer_scale_ratio', build_py)


if __name__ == '__main__':
    unittest.main()
