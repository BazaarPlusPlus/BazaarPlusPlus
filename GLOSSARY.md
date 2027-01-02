# BazaarPlusPlus

The words that more than one project in this repo uses. A project glossary may narrow a term for its own use and links here for the definition; user-facing copy has its own word list in [design/writing.md](design/writing.md).

## Language

### Releases

**Product Release**:
One product version of BPP: the mod, the installer, the **Android App**, and the published record of them. Each platform ships a version at most once and may skip it; the version says nothing about a database schema or about what a user has installed.

**Candidate Build** (候选构建):
An immutable upload of one platform's build for a **Product Release**, made before **Release Promotion**. Before promotion, a platform may replace it with a build of a newer commit without a new version.

**Build ID** (构建标识):
The short commit hash that names a **Candidate Build**.

**Release Promotion**:
The step that fixes one platform's **Candidate Build** as its release and publishes the **Platform Release Manifest**. It needs complete artifacts and a recorded or explicitly waived **Mainland Mirror**; repeating it changes nothing.

**Platform Release Manifest**:
One platform's record of its newest promoted release: its version, downloads, **Managed Payload**, **Mainland Mirror**, and on Android its **Game Adaptations**. The installer and website read it at one address, the mod at another; platforms may be at different versions.

**Release Manifest**:
The newest **Product Release** that every **Lockstep Platform** promoted at the same version. An installer that cannot read its own **Platform Release Manifest** falls back to it, so it never runs ahead of a Lockstep Platform.

**Lockstep Platform** (lockstep 平台):
A platform the **Release Manifest** waits for: Windows and macOS. Android is a release platform but not a Lockstep Platform, so its game-driven cadence never holds back a desktop release.

**Mainland Mirror**:
A verified copy of one platform's download on a server that mainland-China networks can reach, recorded in its **Platform Release Manifest**. It is a manual download fallback, never a second release source or an update endpoint.

### Mod and payload

**Host** (宿主):
A runtime and its adapter between the mod’s shared Core and the game. The Desktop Host uses BepInEx on Windows and macOS, the Android Host uses LemonLoader inside the **Android App**, and the iOS Mono Host starts through Unity in the signed app. The Core knows no loader, engine, or game.
_Avoid_: platform (a release target such as `macos`), loader (one part of a host)

**Payload**:
The files a **Host** loads: on desktop, what the installer installs into the game directory; on Android, what the **Android App** carries and stages. The owner of each file decides what install, repair, and uninstall may change.

**Payload Inventory**:
The one shared list of **Payload** files, with each file's host, platforms, owner, and producer, and the retired files. User data and third-party plugins are not in it.

**Managed Payload** (托管 Payload):
The mod-built part of a **Payload**, published per platform as a signed zip. Desktop requires matching `historyDatabaseUserVersion` and `nonManagedPayloadDigest`. Android permits schema upgrades with a matching digest. On a game or schema change the **Android App** verifies the download before replacing installed Mods so older versions of the **Updater** accept it.
_Avoid_: Android Mod Payload, Mods zip

**Managed Payload Manifest** (托管 Payload 清单):
The signed list of a **Managed Payload**'s files and of the release facts it requires, shipped in the zip and installed beside the mod.

**Updater** (更新器):
The loader-stage component that swaps a staged **Managed Payload** into place before the mod loads. The installer or the **Android App** ships it; it is never part of the Managed Payload and is not the installer's own updater.
_Avoid_: patcher, self-updater

### Android

**Android App** (BPP Android App):
BPP's own Android application. It runs the user's installed official game in its own process with the mod loaded, or opens the official game unchanged. It carries the **Loader Release**, the **Updater**, and its release's **Interop Packages** and **Managed Payloads**, never the game, and has no account. It replaced the retired Android Release APK (official game APKs injected and re-signed by BPP).
_Avoid_: host app (clashes with Host), launcher, BPP APK

**Android Source** (Android 来源):
Where an Android player gets the official game: the publisher's APK or Google Play. The two ship different builds signed by different keys, so each has its own **Game Adaptation**. Not a channel.
_Avoid_: Android channel, store

**Game Adaptation** (适配):
The binding of one **Product Release** to one game build's code. On desktop it is the **Game Assembly Snapshot** the mod compiles against; on Android there is one per **Android Source**: its **Interop Package** and the **Managed Payload** compiled against it.

**Game Code Identity** (游戏代码身份):
What decides whether an installed game matches a **Game Adaptation**: on desktop the digest of the game's managed assemblies, on Android the **Game Code Hash**. A content-only game update leaves it unchanged, so version strings and build numbers play no part.

**Game Code Hash** (游戏代码哈希):
The Android **Game Code Identity**: the hashes of the official game's native code and metadata files.

**Interop Package** (interop 包):
An **Interop Snapshot** packed for distribution and signed for the game code it fits. The **Android App** verifies it and gives it to LemonLoader.

**Loader Release** (加载器发行包):
One pinned LemonLoader release for Android: the native bootstrap, runtime, and loader assemblies that the Android Host compiles against and the **Android App** carries.
_Avoid_: MelonLoader install, loader runtime

**Launch Record** (启动记录):
The file the **Android App** writes before each launch with the mod, naming the App, release, game, and interop of that launch. The mod logs a missing or unreadable record and runs normally.

### Game snapshots

**Game Assembly Snapshot** (游戏程序集快照):
One captured copy of the desktop game's managed assemblies for one platform and one Steam channel, identified by the game's version string. A private build and test input, never part of the **Payload**. Its channel keeps `staging` and `ptr` apart, which the mod's runtime Game Build Channel does not.
_Avoid_: Steam branch copy, game-libs archive

**Interop Snapshot** (互操作快照):
The Android counterpart of a **Game Assembly Snapshot**: the proxy assemblies and generator data made from one official Android build with a pinned toolchain. A private build input, never part of the **Payload**.
_Avoid_: interop dump, IL2CPP managed folder

**Snapshot Lock** (快照锁):
The committed binding of the mod source to its game inputs: one **Game Assembly Snapshot** per desktop platform and channel, and one **Interop Snapshot**, **Loader Release**, and official APK set per **Android Source**. It changes only through a pull request.
_Avoid_: game-libs manifest, Steam buildid pin

**Game Status** (游戏状态):
The published current online game version and **Game Code Identity**, for desktop Steam and for the Android publisher source. The website compares it with each **Platform Release Manifest**.

### Card Catalog

**Card Catalog** (卡牌目录):
The **Card Art**, **Card Text**, **Encounter Catalog**, and **Enchantment FX** of one game build with their index, and the UI kit component that renders them. The website reads the published set; the installer exports its own set from the installed game.

**Card Art** (卡图):
Item and skill artwork extracted from the game, keyed by template ID, with the English card names.

**Card Text** (卡牌文本):
Localized item and skill definitions from the game data, keyed by template ID: tier attributes, tooltip lines, and enchantments. A **Run** can carry values that differ from Card Text.

**Encounter Catalog** (遭遇目录):
Localized encounter definitions from the game data: monster boards, skills, and rewards, merchant and trainer offer rules, event choices, and pedestal behaviors. Loaded only when someone inspects an encounter.

**Enchantment FX** (附魔特效):
The persistent material effect on an enchanted item, published as a material description per item.

### Local data

**Data Root** (数据根目录):
The folder where the mod keeps its local database, screenshots, and replays: in the game directory on Steam, beside the game build on Tempo Launcher, in the game's external files on Android, and under the app's `Documents/` on iOS. The mod, the installer, and the **Android App** must agree on its name, `BazaarPlusPlusV6/` in 6.x and `BazaarPlusPlusV7/` from 7.0.0 ([ADR 0027](docs/adr/0027-v7-cutover.md)). Not the analyzer's state directory.

**Legacy Root** (旧数据根目录):
A **Data Root** that an earlier major version wrote. In 7.0.0, `BazaarPlusPlusV6/` becomes a **Legacy Root**. Only the mod’s one-time migration reads it to import local history. Legacy Roots belong to the user. The installer deletes a root only when the user confirms.

**History-Only Run** (仅历史对局):
A run in the **Data Root** that the mod never seals, uploads, or protects from cleanup: runs imported from V5, and development sample runs. Unlike a **Run**, it is never carried in a **Bundle**.

### Data pipeline

**Bundle**:
The immutable unit of upload, storage, and delivery: exactly one **Run** and at most one **Screenshot**. The mod writes it, the server stores and delivers it, and the analyzer and bot read it.

**Run**:
The immutable facts, battles, card state, and replay inputs of one completed game run, carried in a **Bundle**. It does not include the **Screenshot**.

**Screenshot**:
The optional end-of-run image in a **Bundle**. A Bundle without one is still valid.

**Empty Run**:
A completed **Run** with no wins and no losses: the player left before the first fight. The mod does not seal it, and the server rejects it.
_Avoid_: bot run

**Run Message Stream**:
The messages the game received and the commands it sent during one run, recorded in order as the game's own bytes and carried in the **Run**.
_Avoid_: event stream, replay

**Game Message Schema** (游戏消息结构):
The cumulative layout of the game's network messages, merged across **Game Assembly Snapshots** and used to decode a **Run Message Stream**.
_Avoid_: message map, proto

**Decision Path** (决策路径):
The day-by-day, hour-by-hour sequence of visits and actions projected from a **Run Message Stream**: what was offered, what the player did, and the battle that followed.
_Avoid_: replay, timeline (the battle list)

**Ghost Battle**:
A PvP battle in which one player's uploaded build fought inside another player's run, derived from **Bundles**. The server serves it as a query projection, not as authoritative battle data, and the mod imports it into local history.

**BazaarDB Feed**:
The **Bundles** with a **Screenshot** that the server serves to BazaarDB. BazaarDB owns its cursor and its retries; the server keeps no delivery state.

### Accounts

**BPP Account** (BPP 账号):
A website account with one email address and a password. It can link to the player's game account through a **Bind Code** and keeps an older game account ID that it upgraded from; unlinking keeps the account. Not the QQ bot's binding.

**Bind Code** (绑定码):
A short, single-use code that a **BPP Account** makes on the website and the player enters in the mod's History panel, to link a game account or upgrade the link. It expires after a few minutes.

**Record** (云端战绩):
A **Bundle** that the website shows to a linked **BPP Account** as one of its runs, while the server still keeps the Bundle. It ends when the Bundle expires; unlinking only hides it. In UI copy, "战绩" also names the local History page.
_Avoid_: Run Summary, Run detail copy

### Design

**Design System** (设计系统):
The one cross-platform source of visual and writing rules (tokens, brand mark, brand book, and the copy word list), with the shared web UI kit and its live documentation.
_Avoid_: style guide, theme
