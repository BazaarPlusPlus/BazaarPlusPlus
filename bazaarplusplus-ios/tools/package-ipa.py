#!/usr/bin/env python3
"""Zip the signed device build into a sideloadable IPA named after the Product Release and game build."""
from pathlib import Path
import plistlib
import subprocess
import tempfile
import zipfile

ROOT = Path(__file__).resolve().parents[1]


def package(app, ipa):
    with tempfile.NamedTemporaryFile(dir=ipa.parent, suffix='.tmp', delete=False) as tmp:
        pending = Path(tmp.name)
    try:
        with zipfile.ZipFile(pending, 'w', compression=zipfile.ZIP_DEFLATED, compresslevel=1) as archive:
            for path in sorted(app.rglob('*')):
                archive.write(path, Path('Payload') / path.relative_to(app.parent))
        pending.replace(ipa)
    finally:
        pending.unlink(missing_ok=True)


def main():
    app = ROOT / 'build/ios/device/app-derived/Build/Products/Release-iphoneos/BazaarPlusPlus.app'
    if not app.exists():
        raise SystemExit('Build the device App first: python3 tools/build.py device')
    info = plistlib.loads((app / 'Info.plist').read_bytes())
    subprocess.run(['codesign', '--verify', '--deep', '--strict', str(app)], check=True)
    game = info['BPPGameVersion'].split('-')[0]
    name = f"BazaarPlusPlus_{info['CFBundleShortVersionString']}_ios-aarch64_game{game}"
    ipa = ROOT / 'build' / (name + '.ipa')
    package(app, ipa)
    print(ipa)


if __name__ == '__main__':
    main()
