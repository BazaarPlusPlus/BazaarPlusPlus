import hashlib
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / 'runtime/bridge/app_attest_ios.m'


@unittest.skipUnless(shutil.which('xcrun'), 'requires Apple SDKs')
class AppAttestBridgeTests(unittest.TestCase):
    def test_exports_on_device_and_simulator(self):
        expected = {'_bpp_ios_attest_' + name for name in
                    ('is_supported', 'sign_challenge', 'mark_attested', 'reset_key')}
        with tempfile.TemporaryDirectory() as tmp:
            obj = Path(tmp) / 'bridge.o'
            for sdk, target in [('iphoneos', 'arm64-apple-ios15.0'),
                                ('iphonesimulator', 'arm64-apple-ios15.0-simulator')]:
                with self.subTest(sdk=sdk):
                    subprocess.run(['xcrun', '--sdk', sdk, 'clang', '-target', target,
                                    '-fobjc-arc', '-fvisibility=hidden', '-Wall', '-Werror',
                                    '-c', SOURCE, '-o', obj], check=True)
                    symbols = subprocess.check_output(['xcrun', 'nm', '-gjU', obj], text=True)
                    self.assertTrue(expected.issubset(symbols.splitlines()), symbols)

    def test_registration_retry_acceptance_assertion_and_reset(self):
        digest = hashlib.sha256('bpp-ios-attest:v1:ch-7:ñ:acct'.encode()).digest()
        with tempfile.TemporaryDirectory() as tmp:
            binary = Path(tmp) / 'attest'
            subprocess.run(['xcrun', 'clang', '-fobjc-arc', '-Wall', '-Werror',
                            '-framework', 'Foundation', '-framework', 'Security',
                            '-DEXPECTED_DIGEST=' + ','.join(map(str, digest)),
                            ROOT / 'tests/app_attest_driver.m', '-o', binary], check=True)
            subprocess.run([binary], check=True, timeout=15)
