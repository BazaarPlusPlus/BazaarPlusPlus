set shell := ["bash", "-euo", "pipefail", "-c"]
set positional-arguments

# Build UnityFramework and the host for simulator or device.
build target *args:
    python3 tools/build.py "$@"

# Stage GameData from a local game installation without linking.
stage target *args:
    python3 tools/stage-bundled-game.py "$@"

# Check the simulator bundle and native dependencies.
audit-simulator:
    python3 tools/audit-device.py --target simulator

# Check the device build's native dependencies.
audit-device:
    python3 tools/audit-device.py

# Check the Mono patch series and compile the build scripts.
check:
    if [[ "$OSTYPE" == linux* && ! -d third_party/mono ]]; then echo "Skipping Mono verification (unbootstrapped Linux checkout)"; else python3 runtime/mono/bootstrap.py --check; fi
    python3 -m py_compile tools/*.py runtime/mono/*.py runtime/engine/*.py middleware/*/*.py

# Run the packaging and native runtime tests.
test:
    python3 -m unittest discover -s tests

# Zip the signed device build into an IPA under build/.
ipa:
    python3 tools/package-ipa.py

# Archive and verify a device build, then upload unless --archive-only is set.
testflight *args:
    python3 tools/testflight.py "$@"
