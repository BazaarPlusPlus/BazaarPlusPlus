set shell := ["bash", "-euo", "pipefail", "-c"]
set positional-arguments

check_tasks := "lint assembleDebug assembleRelease"
test_tasks := "testDebugUnitTest testReleaseUnitTest"

# Pin adb to the requested device; without a serial adb refuses an ambiguous target.
# Git Bash must pass Android absolute paths through to adb.exe unchanged.
adb := 'MSYS_NO_PATHCONV=1 "${ADB:-adb}" ${ANDROID_SERIAL:+-s "$ANDROID_SERIAL"}'

# Lint the App and build the debug and release APKs; a build without a staged runtime launches the game without BPP.
check:
    ./gradlew --no-daemon {{ check_tasks }}

# Run the App's JVM unit tests.
test:
    ./gradlew --no-daemon {{ test_tasks }}

# Run the check and test task sets in one Gradle invocation for CI.
ci:
    ./gradlew --no-daemon {{ check_tasks }} {{ test_tasks }}

# Stage the Android App Runtime under build/runtime/ from the locked Loader Release (fetches from the game-libs store).
stage-runtime:
    bun ../release/android/android-app.ts stage-runtime

# Write the Interop Package of the lock entry android-<source> to build/interop-<source>.zip (fetches from the game-libs store).
[arg('source', pattern='publisher|play')]
interop-package source='publisher':
    bun ../release/android/android-app.ts interop-package --source {{ source }}

# Build and install the debug App on ANDROID_SERIAL, or the only connected device.
install:
    ./gradlew --no-daemon assembleDebug
    {{ adb }} install -r app/build/outputs/apk/debug/app-debug.apk

# Copy build/interop-<source>.zip into the debug App's private files as a Development interop: BPP launch then skips the manifest.
[arg('source', pattern='publisher|play')]
push-interop source='publisher':
    {{ adb }} push build/interop-{{ source }}.zip /data/local/tmp/bpp-interop.zip
    {{ adb }} shell run-as com.bazaarplusplus.android.dev sh -c "'mkdir -p files/dev && cp /data/local/tmp/bpp-interop.zip files/dev/interop.zip'"
    {{ adb }} shell rm /data/local/tmp/bpp-interop.zip

# Make a throwaway key and certificate in build/dev-signing/ and have the debug App trust the certificate for interop statements.
dev-signing-key:
    mkdir -p build/dev-signing
    [ -f build/dev-signing/key.pem ] || openssl req -x509 -newkey rsa:2048 -nodes -days 3650 -subj "/CN=BazaarPlusPlus development" -keyout build/dev-signing/key.pem -out build/dev-signing/cert.pem
    openssl x509 -in build/dev-signing/cert.pem -outform DER -out build/dev-signing/cert.der
    {{ adb }} push build/dev-signing/cert.der /data/local/tmp/bpp-trusted-cert.der
    {{ adb }} shell run-as com.bazaarplusplus.android.dev sh -c "'mkdir -p files/dev && cp /data/local/tmp/bpp-trusted-cert.der files/dev/trusted-cert.der'"
    {{ adb }} shell rm /data/local/tmp/bpp-trusted-cert.der

# Print the development key's base64 signature of the interop statement for <zip>; <purpose> is "release <version>".
dev-sign-interop zip il2cpp metadata purpose:
    bun ../release/android/android-app.ts dev-sign-interop --zip "$1" --il2cpp "$2" --metadata "$3" --purpose "$4"

# Have the debug App read releases from http://127.0.0.1:<port> through adb reverse; serve the public installer/ layout there, from latest/mod/android-aarch64.json down.
dev-manifest-port port:
    {{ adb }} reverse "tcp:$1" "tcp:$1"
    {{ adb }} shell run-as com.bazaarplusplus.android.dev sh -c "'mkdir -p files/dev && echo $1 > files/dev/manifest-port'"

# Point the debug App's background Ghost Battle poll job at http://127.0.0.1:<port> through adb reverse.
dev-ghost-poll-port port:
    {{ adb }} reverse "tcp:$1" "tcp:$1"
    {{ adb }} shell run-as com.bazaarplusplus.android.dev sh -c "'mkdir -p files/dev && echo $1 > files/dev/ghost-poll-port'"

# Simulate a Ghost Battle notification on the debug App with a 22-char opaque locator (or trigger an immediate poll).
dev-ghost-notify locator:
    {{ adb }} shell am broadcast -n com.bazaarplusplus.android.dev/com.bazaarplusplus.android.DevGhostPushReceiver --es action simulate_notify --es locator "$1"

dev-ghost-poll-now:
    {{ adb }} shell am broadcast -n com.bazaarplusplus.android.dev/com.bazaarplusplus.android.DevGhostPushReceiver --es action trigger_poll

# Remove every development override (manifest port, Development interop, trusted certificate, game package) from the debug App.
dev-reset:
    {{ adb }} shell run-as com.bazaarplusplus.android.dev rm -rf files/dev

# Sign the debug App's game in through its Log In form with config.toml [game]; pass --help for details.
dev-login serial *args:
    bun ../scripts/android/android-login.ts "$@"
