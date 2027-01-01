<div align="center">

<img src="bazaarplusplus-installer/src-tauri/icons/icon.png" alt="BazaarPlusPlus" width="128" height="128" />

# BazaarPlusPlus

**Born of Passion** · An in-game mod for [_The Bazaar_](https://www.playthebazaar.com) on Windows, macOS, Android, and iOS

[中文](README.md) · [Website](https://bazaarplusplus.com) · [Download](https://bazaarplusplus.com/download?lang=en) · [Tutorial](https://bazaarplusplus.com/tutorial?lang=en) · [Release Notes](https://github.com/BazaarPlusPlus/BazaarPlusPlus/releases) · [Ko-fi](https://ko-fi.com/cauyxy)

[![Version](https://img.shields.io/badge/version-6.9.7-6dd9a0?style=flat-square)](https://bazaarplusplus.com)
[![License](https://img.shields.io/badge/license-MIT-e8c87a?style=flat-square)](LICENSE)
[![Platform](https://img.shields.io/badge/platform-Windows%20%7C%20macOS%20%7C%20Android%20%7C%20iOS-c1875a?style=flat-square)](https://bazaarplusplus.com/download?lang=en)

</div>

---

BazaarPlusPlus leaves game balance alone and adds information and records: a card collection browser, ten-win build recommendations, run history with combat replays, enchant and upgrade previews, a combat status bar, and more.

## Download and Install

Get the package for your platform from the [download page](https://bazaarplusplus.com/download?lang=en); step-by-step instructions are in the [tutorial](https://bazaarplusplus.com/tutorial?lang=en).

- **Windows / macOS**: close the game, run the installer, then launch the game once. The **Card Collection** button on the main menu means it worked. The installer also repairs, uninstalls, and updates.
- **Android (experimental)**: install the official _The Bazaar_ first, then the BazaarPlusPlus APK (arm64, Android 10+), and start the game from BazaarPlusPlus. Feedback: [Issues](https://github.com/BazaarPlusPlus/BazaarPlusPlus/issues) or QQ group 1083470305.
- **iOS (beta)**: supports iPhone and iPad (iOS 15+) via [TestFlight](https://testflight.apple.com/join/3bpgrYy6) (open in Safari) or local builds (see [`bazaarplusplus-ios/`](bazaarplusplus-ios/)). Feedback: [Issues](https://github.com/BazaarPlusPlus/BazaarPlusPlus/issues) or QQ group 1083470305.
- **Linux / Steam Proton (unofficial community build)**: community-maintained at [yceachan/BazaarPlusPlus](https://github.com/yceachan/BazaarPlusPlus/releases). Report problems on that fork's [Issues](https://github.com/yceachan/BazaarPlusPlus/issues).

## Features

Desktop includes Windows and macOS. ✅ supported　— not available

| Feature                                           | Desktop | Android | iOS |
| ------------------------------------------------- | :-----: | :-----: | :-: |
| Card collection and ten-win build recommendations |   ✅    |   ✅    | ✅  |
| Run history, favorites, and notes                 |   ✅    |   ✅    | ✅  |
| Combat replays and Ghost Battles                  |   ✅    |   ✅    | ✅  |
| Combat status bar and speed controls              |   ✅    |   ✅    | ✅  |
| Enchant, upgrade, and detailed previews           |   ✅    |   ✅    | ✅  |
| In-run voice subtitles                            |   ✅    |   ✅    | ✅  |
| Replay recording                                  |   ✅    |    —    |  —  |
| Automatic end-of-run screenshots                  |   ✅    |   ✅    | ✅  |
| OBS stream overlay                                |   ✅    |    —    |  —  |

- **Background upload & website**: runs and replays upload outside active runs to power Ghost Battles and the website's [hero statistics](https://bazaarplusplus.com/heroes?lang=en); the website also hosts the [game codex](https://bazaarplusplus.com/codex?lang=en). Battle data with account IDs and display names removed may be kept longer for analysis and research.
- **BPP Account & reviews**: once bound, view your ranked runs uploaded in the last 8 days, inspect encounter-choice reviews, and optionally create 30-day public share links; runs expire with the uploaded data, while earned titles and achievements are kept permanently.
- See the [tutorial](https://bazaarplusplus.com/tutorial?lang=en) for the full feature list and platform differences.

## Development

| Directory                                                | Contents                                                                                                                                                                                                         |
| -------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| [`bazaarplusplus-mod/`](bazaarplusplus-mod/)             | The in-game mod: shared Core, desktop BepInEx Host, Android LemonLoader Host, and iOS Mono Host                                                                                                                  |
| [`bazaarplusplus-installer/`](bazaarplusplus-installer/) | Desktop installer (Tauri 2 + React)                                                                                                                                                                              |
| [`bazaarplusplus-android/`](bazaarplusplus-android/)     | Android app: launches the official game and loads the mod                                                                                                                                                        |
| [`bazaarplusplus-ios/`](bazaarplusplus-ios/)             | iOS app: runs the game and loads the mod on iPhone and iPad                                                                                                                                                      |
| [`bazaarplusplus-server/`](bazaarplusplus-server/)       | Cloudflare Worker: Bundle upload, Ghost discovery, BazaarDB delivery, BPP Accounts, and Records                                                                                                                  |
| [`bazaarplusplus-bot/`](bazaarplusplus-bot/)             | QQ commands, account bindings, and player report images                                                                                                                                                          |
| [`bazaarplusplus-analyzer/`](bazaarplusplus-analyzer/)   | Turns Bundles into hero and build snapshots                                                                                                                                                                      |
| [`bazaarplusplus-site/`](bazaarplusplus-site/)           | [Website](https://bazaarplusplus.com) (downloads, codex, hero statistics, and cloud records)                                                                                                                     |
| Shared packages & release                                | UI kit ([`packages/ui/`](packages/ui/), [`bazaarplusplus-ui-docs/`](bazaarplusplus-ui-docs/)), run projection ([`packages/runs/`](packages/runs/)), design tokens ([`design/`](design/)), version and release ([`VERSION`](VERSION), [`release/`](release/)) |

```bash
just setup    # Local config, locked dependencies, Git hooks
just doctor   # What is still missing on this machine
just          # Every command, grouped by project
```

Toolchains, game assemblies, and Android smoke tests are in the [development guide](docs/development.md); releases are in the [product release guide](docs/release.md); visual rules are in the [design guide](docs/design.md) (all three in Chinese). Cross-project terms are in [`GLOSSARY.md`](GLOSSARY.md), cross-project decision records in [`docs/adr/`](docs/adr/), and cross-project conventions in [`AGENTS.md`](AGENTS.md).

> [!IMPORTANT]
> If you build on top of this project, follow _The Bazaar_ official [Mod Policy](https://www.playthebazaar.com/mod-policy).

## Acknowledgements

Inspired by [BazaarHelper](https://github.com/Duangi/BazaarHelper) and [BazaarPlannerMod](https://github.com/oceanseth/BazaarPlannerMod); data reference [bazaardb.gg](https://bazaardb.gg); built on [BepInEx](https://github.com/BepInEx/BepInEx), [LemonLoader](https://github.com/LemonLoader) (built on [MelonLoader](https://github.com/LavaGang/MelonLoader)), [Harmony](https://github.com/pardeike/Harmony), [Tauri](https://tauri.app), [FFmpeg](https://ffmpeg.org), and more.

Thanks to all our [supporters](https://bazaarplusplus.com/support?lang=en). To support continued maintenance, head to [Ko-fi](https://ko-fi.com/cauyxy).

## License

The source code is licensed under the [MIT License](LICENSE). The `BazaarPlusPlus`, `Bazaar++`, and `BPP` names, logos, and app icons are not covered by MIT; see the [Trademark and Brand Policy](TRADEMARKS.md).
