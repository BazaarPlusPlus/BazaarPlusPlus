# BazaarPlusPlus Android App

Android App-specific terms. Cross-project terms (Android App, Game Code Hash, Game Adaptation, Interop Package, Launch Record, Managed Payload, Android Source) are defined in [the root glossary](../GLOSSARY.md).

## Game loading

**Installed Game**:
The official `com.tempogames.thebazaar` as reported by Android's package manager: its base APK, split APKs, `versionCode`, `lastUpdateTime`, and signing certificate sha256s (which identify its Android Source). The App reads it and never writes to it.

**Game Class Loader**:
The `PathClassLoader` the App builds over `bridge.dex` and every Installed Game APK, with the Library Links directory as its native search path. The game's Java code and the Bridge Activity run in it.

**Bridge Activity**:
`GameActivity` in `app/src/bridge/`, a subclass of the game's `UnityPlayerActivity` defined by the Game Class Loader. `GameComponentFactory` instantiates it; it wraps its base Context in a Game Context.

**Game Context**:
`GameContext`, the `ContextWrapper` (backed by `GameApplication`, an `android.app.Application` subclass for `getApplicationContext()`) that reports the official game's package name, `ApplicationInfo`, and resources while keeping every writable directory inside the App's sandbox.

**Library Links**:
The directory under the App's `no_backup/` that symlinks each of the game's native libraries together with the App's `libmain.so` and `libe_sqlite3.so` into one native search path for the Game Class Loader.

## Runtime and staging

**Android App Runtime**:
What the App APK carries for LemonLoader: `assets/lemon-runtime.zip.xz` (one uncompressed zip of the Loader Release's assets and the Updater as the packaged deployment, compressed as a whole with xz), `assets/bpp-runtime.json`, and the native libraries under `jniLibs/`. Written by `release/android/android-app.ts stage-runtime`.

**Carried Release**:
The release bundled inside a release APK so it can run without a download: under `assets/bpp-release/`, `interop.zip.xz` and `managed.zip.xz` hold the files of every Game Adaptation's Interop Package and Managed Payload, `packages.json` lists each package's files by the sha256 of its zip, and `release.json` is its Platform Release Manifest without `app` (`release/CarriedRelease`). A launch unpacks a bundled package when `packages.json` lists the sha256 the manifest names and falls back to the bundled manifest when no live manifest can be read.

**Loader Deployment State**:
The `.lemonloader-*` markers and generated files under the App's `MelonLoader/` files directory. `LoaderDeployment` resets them whenever the App's `versionCode` or the Interop Package changes so LemonLoader deploys the new runtime instead of silently reusing the old one.

**Launch Tier**:
The `launch/LaunchGate` decision for the Installed Game against the Platform Release Manifest's `adaptations`: `NORMAL`, `NEWER_WAITING`, `OLDER`, `NOT_INSTALLED`, `ANDROID_RELEASE_APK`, plus `OFFLINE_NO_CACHE`. A Game Code Hash matching any adaptation resolves to `NORMAL` with that adaptation; otherwise only the adaptation for the installed game's Android Source (by signer) is compared (root ADR 0012).

**Release Cache**:
`release/ReleaseCache`, the last decoded Platform Release Manifest stored in internal storage (`files/release/`, or `files/release-dev/` for a Development Origin) for offline launches.

**Staged Version**:
The Managed Payload version the App last staged into the Data Root's `Updates/` (`files/managed-staged.txt`). If the installed Mods are still older and `Updates/<version>/` is gone, the Updater rejected it and the launcher reports that the last plugin install failed.

**Staged Game**:
The Game Code Hash of the last staged Game Adaptation (`files/managed-staged-game.txt`). A missing or different hash, or a change in `historyDatabaseUserVersion`, triggers replacement regardless of version. With a matching `nonManagedPayloadDigest`, the App verifies and stages the download before removing the installed Mods and manifest so older Updaters accept it. Desktop requires both fields to match.

## Development overrides

**Development Origin**:
A debug build's local release source `http://127.0.0.1:<port>`, configured by `files/dev/manifest-port` (`just android::dev-manifest-port`) over `adb reverse`, serving the public bucket's `installer/` layout; debug builds also trust `files/dev/trusted-cert.der` (`just android::dev-signing-key`) for interop statements. Release builds have neither (`app/src/release/.../DevOverrides`).

**Development Interop**:
An Interop Package placed at `files/dev/interop.zip` in the debug App's internal storage by `just android::push-interop`. While present, BPP launch uses it and skips the manifest, Managed Payload staging, and Launch Record (deleting any stale record), overriding any Development Origin.
