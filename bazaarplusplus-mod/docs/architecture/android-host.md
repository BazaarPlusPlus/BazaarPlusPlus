# Android Host

`AndroidMod` is a LemonLoader MelonMod on CoreCLR (`net10.0`). Under
`bazaarplusplus-mod/`, `src/BazaarPlusPlus.Android/` links the Android/iOS
[Mobile UI](mobile-ui.md) in `src/BazaarPlusPlus.Mobile/`.

## Build and deploy

- `build/InteropPath.props` selects the Interop Snapshot and Loader Release
  from `build/game-libs.lock.json`. Use generated Il2CppInterop
  and loader-supplied MelonLoader, Harmony and runtime.
  No desktop Managed snapshot, publicizing or generated deps file. Reference
  Core's net10 output (including Storage and ModApi). Link only Mobile UI.
  Copy pinned serializer dependencies locally.
- Both sources bind `Bazaar.Sdk` directly. Read ID, token and rank from
  `AccountSessionCoordinator`. Profile notifications complete
  refresh only on a new ranking instance. The build probe logs
  `sdk_environment` from `Config.GetSdkEnvironment()`. Staging and Ptr
  isolate preview runs. Only older clients without that method use `Config.ServerOption`.
- Root `../release/payload.json` drives `../release/generated/Payload.targets`.
  `just mod::android-deploy` uses `run-as` on the debug App. BPP assemblies
  go in `MelonLoader/Mods/`, third parties in `MelonLoader/UserLibs/`.
  Zip that managed subset. The App owns the Updater in
  `MelonLoader/Plugins/` and ships `libe_sqlite3.so` in `lib/arm64-v8a/`.
  External UserLibs is noexec. SQLite there fails at first open.

## Startup, frames and shutdown

- `AndroidHostRuntime` owns resources. Data Root
  `BazaarPlusPlusV6` sits beside MelonLoader. `IniSettingsStore`
  reads `MelonLoader/UserData/BazaarPlusPlus.cfg`. `MelonLogSink` forwards
  BppLog to MelonLogger. Wrong scope prefixes silently drop events. Use
  `android.end_of_run.*` under Android for capture.
- Before recording, `AndroidLaunch` reads adjacent `BazaarPlusPlus.launch.json`
  once via Core's shared Updater reader `LaunchRecordReading`.
  Missing is normal for development deploys. Unreadable, invalid, unknown
  schema, wrong PID or mismatched Mods release means Untrusted. Log mode and
  reason at `android.launch_record.read`. Both cases still allow uploads,
  Ghost sync and bundle Runs. Valid records supply game ID and
  `RuntimeDigest` for [self-update](self-update.md).
- `[Android] PatchMode` installs independently per class. Enabled adds
  interactions, observe monitors, disabled skips hooks. All start
  overlays and recording. Unreadable settings
  default hooks to enabled but prevent recording, sealing and uploading
  (`android.settings.load_failed`, then `android.record_chain.start_failed`).
- `AndroidInteractionLifecycle` isolates History startup failure.
  `AndroidPatchHost.Features` publishes a complete `AndroidInteractionFeatures`
  including version check. Idempotent stop retires it before touch,
  History, replay, panels, font, pump and recording, in order.
- Frames bind and pump `AndroidMainThread` before login, the guarded
  power tick, recording, replay and panels. Touch and feature ticks precede font, settings, rental,
  version/prompt, label refresh and JIT warmup. Late frame handles collection
  ownership, tooltips and portraits. Scene load releases upgrade, resets
  combat and portraits, advances panels and starts menu checks.
- LemonLoader supplies no pause/focus callbacks. Mount `AndroidAppLifecycle`
  on its own DontDestroyOnLoad object on frame one in every mode. Unity pause
  suspends touch and parks `BundleSealCoordinator` after its current pass.
  Resume immediately scans including job discovery. Jobs persist, uploads
  tick only on frames. The Android run-log writer batches with a 175 ms
  linger. SQLite keeps DELETE journaling and FULL synchronization.
  Log focus only (the notification shade steals it).
- `AndroidAudioBankSupervisor` polls FMOD every 1.5 s. On manager change
  shrink only an empty default VO cache from eight banks to four. Sweep
  tutorial banks as a loaded pair in the lobby when tutorial VO is silent
  and both bank load queues are empty. Music also needs two consecutive
  quiet polls without a soundtrack and no pending soundtrack window load.
  Protect master, common and board banks.
- In Enabled mode, `AndroidSoundtrackWindowController` intercepts
  `SoundManager.LoadSoundtrack`, `PlayTrack`, `UnloadSoundTrack` and
  `SoundMenuHandler.StartMenuAudio` (only when all four patches install) via
  shared `SoundtrackWindowPolicy` to bound in-run music banks to a 2-track
  sliding window (active track + 5 s delayed next-track preload, deferred 2
  pump frames off FMOD callbacks) instead of the native 20 s loop loading the
  entire playlist. Manager state is keyed by native pointer with stale-manager
  isolation, async waits run on `AndroidMainThread` via `Il2CppTasks` (no
  early bank-load timeout), replay PvE music pairs are externally protected,
  initial track playback yields to active combat audio, failed initial loads
  roll back, and residual music banks are swept on unload or menu audio entry.
- Debug-only `DevOverrides` access to `DevLoginMailbox` goes via
  `GameSession.prepare`. `AndroidDevLogin` waits for a bound form, submits
  once and reports request ID, process and version after `PlayNowValidated`
  and profile load. Treat negative notices as final only back on a settled form.
  Resume/manual requests observe only. Landing and LoginOptions mean signed
  out. Game owns auth, CLI expiry/cancel/cleanup. Separate from
  Walkthrough Control.

## Gotchas

### ARM64 hooks and native calls

- Audit **both locks** for new Harmony instance targets or game changes.
  Resolve assembly and method token in `MethodAddressToToken.db`,
  map the offset through the executable ELF segment of `libil2cpp.so` and
  trace `x0` across calls at direct `bl` and tail `b` sites. Even a class
  with fields can ignore its receiver. Il2CppInterop wraps receivers and
  reference arguments before prefixes, even without `__instance`.
  `Il2CppObjectPool.Get` can fault reading the class before any guard runs.
- **Never hook RenderPassiveEffects.** After `LoadQuestDataForCurrentCard`,
  `RenderCardUI` sets only x1/x2. Use `RenderCardContents`. `HandleTooltip`
  saves the handler in x23 and `ApplyPreviewTooltip` loads and type-checks
  it. Contents saves it in x21 and restores x0 for RenderCardUI
  ([#1431](https://github.com/BazaarPlusPlus/BazaarPlusPlus/issues/1431)).
- `CombatSimHandler.SetSpeed` ignores its receiver. Depending on
  `ShouldFastForward` it can be 0 or 1, or a class pointer on final reset.
  Null-only probes miss first-fight fast-forward crashes.
  `CombatPlaybackSpeedDetour` uses the loader's `DetourProvider`, forwarding
  opaque receiver and method pointer and changing only speed. Check
  `combat_speed_hits`. Avoid `CinemachineBrain.PushStateToUnityCamera`
  (ref CameraState caused SIGSEGV). Follow argumentless LateUpdate instead.
- AOT positioning bypasses managed stubs. `TooltipDockDetours`
  re-docks after native placement. Match the Cdecl ABI, including trailing
  method pointer, byte flags/results and Vector3 by value (three ARM64
  floating-point registers). Root callback delegates for process lifetime,
  retain original trampolines and contain managed exceptions at the boundary.

### Interop and threading

- IL2CPP nullable getters can proxy boxed T. HasValue/Value corrupt
  attributes and ranks. Read backing storage or `AndroidGameIds.Unboxed`
  for section, socket, tier, size and enchantment. Generated setters and
  constructors unbox through `Il2CppObjectBaseToPtrNotNull`. Use
  `AndroidGameIds.Optional` for an empty proxy. Null can lose replay portraits.
- Rebuild struct-proxy bools with `AndroidGameIds.Canonical`. A tuple's
  renderedWithIcon read true but behaved false in `TooltipTypography.ColorKeywords`,
  duplicating icons. Cause unknown.
- Size interop arrays with **long** literals (0L, 4L). Int binds the IntPtr
  overload and wraps address 0 or 4 (empty loadout, GetWorldCorners crash).
  Native structs emitted as `Il2CppSystem.ValueType` classes pass boxed
  headers where generic arguments expect unboxed data. Avoid InstanceId
  dictionary lookups. Use `Data.ContainsCard(string)` and `Data.GetCard(string)`.
- Inject MonoBehaviour types with an IntPtr constructor and
  `ClassInjector.RegisterTypeInIl2Cpp<T>()` before AddComponent. Unity drives
  Update. StartCoroutine expects an IL2CPP IEnumerator. For managed iterators
  use `MelonCoroutines.Start` (null and WaitForSeconds resume).
- Generated wrappers can throw `MissingIl2CppInternalCallException` for
  ICalls stripped from `libunity.so`. Portraits use Renderer.enabled
  (game toggles active objects) and MaterialPropertyBlock.HasProperty for
  stencil. Reject packed sprites before hiding originals. For synchronous
  readback use Graphics.Blit, ReadPixels and GetPixels32.
  Avoid forceRenderingOff, SystemInfo.supportsAsyncGPUReadback,
  AsyncGPUReadback.Request(Texture, …) and MaterialPropertyBlock.HasFloat.
  On both channels use Input System Pointer and Keyboard. Avoid legacy
  Input, sleep timeout and stack trace getters, run-in-background and
  background priority setters, and stripped QualitySettings knobs. Guard
  the Log and Warning stack trace setters together before interaction startup
  so a missing setter cannot disable touch UI.
- LemonLoader installs no SynchronizationContext. Pool-thread IL2CPP calls
  can fault natively. Enter History and replay under `AndroidMainThread`
  (taps via `UiActions.OnTap` and `AndroidUiActions.Run`). Poll game tasks
  each frame via `Il2CppTasks`. Direct await compiles but bypasses the pump.
  Off-thread `AndroidHistoryPorts` returns zero/null for clock, profile,
  auth and PlayerPrefs link hint.
- Keep Task.Run, WhenAll, WhenAny and ConfigureAwait out of
  `SavedReplayPlayback` and `SavedReplayLifecycle`. Only `PendingSavedReplayRead`
  runs on the pool there. Live Build fetch uses ConfigureAwait(false). Post
  through the port before `LiveBuildPanelState.CompleteRefresh`. Check both
  thread flags in `touch.live_build.refresh_completed`.

## Recording and publication

- `AndroidComposition` starts Core's RunLifecycleModule, RunLoggingModule,
  BundleSealCoordinator then UploadPump. Frame ticks send sealed Bundles to
  `POST /bundles` with `android-aarch64`. Pass `AndroidComposition.DatabaseOptions`
  (DELETE) to **every** store, composer, sealer and pump. Defaults switch
  to WAL, breaking single-file adb pull. History uses busy_timeout on writes.
- `NetMessageReceivePatch` feeds run initialization, PvP and received messages.
  `NetMessageProcessor.Receive(INetMessage, bool)` recurses into aggregates.
  Exclude tournament playback via flag, start state or spectator service.
  Record children at aggregate arrival, skip repeated addresses during
  recursion and clear on the next outside message (addresses get reused).
  `CombatSimulatePatch` publishes `CombatSimObserved`.
- `RunMessageStreamCommandDetour` closes `HttpGameClient.SendCommand<T>` for
  command types, detours each shared body once and forwards arguments
  unchanged. `AndroidRunMessageStream` pairs commands by response
  address from the game's task, which keeps the response alive.
- A battle can arrive in one frame. `AndroidJitWarmup` budgets 1 ms/frame
  for methods including nested types and message wrapper initializers.
  For missed generic instantiations,
  `PvpBattleReadsRehearsal` tries one read per frame in-run outside fights.
  Read player in capture Tick and messages only inside an unused sim's Accept
  (their validity window). Retry exceptions and empty hands. Look for
  `android.jit_warmup.completed` and `pvp_battles.reads.rehearsed`.
- At `PvpBattleCaptureWindow` close, `AndroidPvpBattleReads` serializes proxies
  on main with `Il2CppMessagePack.MessagePackSerializer.Serialize<T>`, concrete
  message type and `MessagePackConfig.Options`. Managed MessagePack cannot
  read proxies. Skip round trips. Core's RunPayloadComposer uses
  `AndroidPvpBattleEvidence` on pool for structural MessagePack checks and
  managed card enums only. First game decode at playback can fail after
  bundling (`combat_replay.playback.failed`).
- `AndroidBattlePersistenceQueue` sends detached bytes and managed facts to
  one worker. Under ReplayPayloadOperationGate save payload then battle via
  PvpBattleCatalog. Bounded lease timeout or payload failure still saves
  replay state missing. Overflow persists synchronously.
  `android.pvp_battle.recorded` times persistence.
- Publish in capture order from `AndroidComposition.Tick`. Protect pending
  IDs through publication, then complete ReplayPersistenceStateTracker for
  seal recomposition. Run Logging waits for all results before
  `CombatReplayPersistenceDrained`. Drain briefly before Core stops. Accepted
  writes continue without game events but process death can interrupt them.
  On startup ReplayPayloadMaintenanceService sweeps CombatReplays once on
  pool for orphans, lost files and retention.

### End-of-run screenshot

- Enabled mode and `[BazaarDB] UploadScreenshots` gate capture. Only requested
  Ranked Bundles add JPEG at seal. Keep `bundle_screenshot_requested`
  aligned. After BundleSealCoordinator.InputConvergenceWindow (two minutes
  from run end) seal Run-only even if paused. Keep the PNG.
- `AndroidEndOfRunCapture` follows EndOfRunCaptureWorkflowCore. Block Continue
  through one capture. Wait for summary transition, reveal and skills. Raw
  CreateRawGraph never sets FaceUp and roots stay still. Sample local poses
  below each Animator excluding particles. Require 0.5 s still after observed
  motion or 1.5 s without motion. Capture degraded after 8 s.
- HUD already hidden, hide tooltip and read after WaitForEndOfFrame. Write
  PNG and run_screenshots off main. Hook summary tracks end_of_run_attempts,
  end_of_run_frames and end_of_run_continue_blocks.

## Touch, settings and graphics

### Native controls

- `AndroidSettingsDock.Register` supplies Core's SettingsDockEntryRegistry.
  BppSettingsDockCatalog and BppSettingsSectionRules drive grouped controls,
  order, state and taps. Prefix ScrollSpyController.Awake before it wires
  _entries. Clone Support, navigation toggle and native row controls. Hide
  auto-save footer and extend split container using rect corners (bounds
  include scrolled content). Roll back entries, footer and frame on failure.
- Keep row sizes. Grow gaps and transparent hit areas to 48 dp.
  TMP_Dropdown options need 48 dp too. Grow template Toggle, content with
  padding and template together or end options clip. Reset from native
  sizes after OnEnable rereads settings (first tick), on screen-key changes
  and immediately on language change. Compare android.settings.touch_targets
  with android.settings.section_visibility 1 s later.
- `[StreamerMode] EnableNameOverride` refreshes live banners and restores
  native masking. Exclude SearchOpponentTransition._opponentView._bannerController
  even for identical names. Match _heroName.text to profile username, mask
  or Anonymous. All UpdatePlayer overloads call SetHeroName. Skip the struct
  overload and take only name and ID in the other prefixes (nullable position).
- `AndroidTouchUi` warms Ten-Win Builds and ticks menu entries, while deferring
  closed-panel Collection catalog warmup until Collection opens (matching iOS #1558).
  Panels have no hotkey or switch. Clone a lobby MENU tile after native tiles and a fight
  row after Resume, tightening spacing. Strip native behaviours, close menu
  before opening History. Dim in combat and the fight row also during replay.
- `AndroidNativeHud` finds lobby, hero-select or fight gear every 0.5 s only
  outside combat/replay without an active anchor. Retain hidden fight gear
  to avoid relayout. Relayout on search (touch_icon_relayouts).
  Borrow round art without callbacks. `TouchHudIcons` loads the embedded book, History and crowned-card icons,
  `NetworkLatency` signals and `DesktopKit` popover art under desktop resource names. Rasterize only play/pause. Drop CPU
  pixels after cutting sprites, including History badges.
- `AndroidOverlayPanels` delegates combat, frame count and release without
  IL2CPP. Core's OverlayPanelHost ticks panels and non-opening HUD with
  WalkthroughControl over Data Root. One open panel. Combat can start
  without a scene load, so close and block opens each combat frame. Preserve
  reasons via MobilePanelHandle on close, layout failure or replay. Advance
  scene token, close/notify, then release rentals.
- Back closes modal before panel before native Escape. Prefix both
  PopupManager.HandleEscape and OnOpenSettings synchronously. Tick also
  reads Keyboard.escapeKey. Stamp consumed frame to prevent double close.
  One Graphic per object. Pass fill to TouchHistoryUi.TapArea or a
  second Image returns null.

### Screen Fill and playback

- On enabled HUD ticks ScreenFill lowers LetterBoxManager's 16:10 floor
  to 1:1, invalidates cached size and retains the 21:9 ceiling.
  Widen vertical FOV after CinemachineBrain.LateUpdate to
  preserve horizontal coverage down to about 1.36:1.
- Below that, zoom up to 1.3× relative to 16:10 framing, keeping at least
  1.12× native vertical view. Raise camera to put vault just above bottom.
  Center combat clock above board. Mirror vault through BoardManager.boardCenter
  for top left. Move smaller day clock there toward camera to clear foliage.
- Height-based 3840×2160 clips settings and hero picker. Shift
  matchWidthOrHeight toward width just enough for 16:10 content, excluding
  tooltips. At 16:10 or wider restore retained canvases including hidden
  popups and stop scanning. Restore day clock/day change and skip lookups.
- `AndroidPowerGovernor` probes Battery Saver and thermal state every 5 s
  and on wake. In `[Graphics]`, FrameRateMode defaults to Game. Fixed 30
  and 60 request those targets. Auto requests 30 and boosts to 60 for
  300 ms after input unless hot (thermal state ≥ 2). Battery Saver caps at
  30. Use the tightest available thermal cap. FrameRatePriority defaults
  on (matching iOS) so single-frame spikes and idle transitions do not
  trigger native DynamicFrameCapping while thermal caps still enforce
  limits. For priority, explicit modes or saver, hold DynamicFrameCapping
  off when the controller permits it, restoring held presets on release.
  Under Adaptive Performance only the target can be controlled.
- OnDemandRendering keeps interval 1 during boot/intro (`AppState.CurrentState == null`),
  combat, pause, active board animations (`PerformanceController.IsBoardUpdating()`,
  polled only as idle approaches — 14 s in smooth gameplay, 4 s on non-lobby open
  panels, or 1.5 s in battery modes — backing off conservatively on transient errors),
  and replay, including all ReplayState recap playback. Static End-of-Run gets 20 s
  at interval 1 to cover the 8 s capture reveal deadline. Under normal power,
  Game and 60 modes match iOS (`TouchIdleFrameInterval`): wait 15 s in a run
  or 5 s on static screens/panels before reducing to a 30 FPS floor
  (`max(1, fps / 30)`). In 30/Auto modes or Battery Saver, idle starts at 2.5 s
  with interval 2 (3 in saver) and steps at 20 s to 3 (≤ 30 FPS) or ~15 rendered
  FPS above 30, while open panels keep interval 1 until 5 s idle above 30 FPS (then 2).
  Input uses a zero-allocation `Pointer.current`/`Keyboard.current` fast path and
  checks all active `Touchscreen.current.touches` when waking from idle, in Auto mode,
  or as idle approaches. Lobby static-screen status caches on state changes and re-verifies
  at low frequency before idle. Input or wake restores BPP-owned intervals to their
  pre-takeover baseline immediately in Update; idle intervals apply in LateUpdate
  (after `PerformanceController.Update` and after re-checking live activity) using
  `max(foreign, desired)` so gameplay board idle pacing survives native per-frame
  resets, steps down cleanly, and releases ownership whenever an external pacer
  writes a different value. Log `android.power.idle_pacer_detected` once when a
  foreign interval above 1 is observed.
- Wake, input and playback renew the 150 s screen-awake grace (60 s in
  saver). State changes alone reset render activity. After grace allow
  system sleep unless downloading or KeepScreenAwake is enabled.
  Saver, heat or playback defer automatic upload attempts (closed-panel
  Collection catalog warmup is always deferred until Collection opens,
  matching iOS #1558). Pending attempts stay armed, explicit flushes bypass
  deferral and active uploads continue. Continuous saver pauses automatic
  attempts until disabled, as on iOS in Low Power Mode.
- On startup in Enabled mode, cap `Shader.maximumChunksOverride` to 2
  (when uncapped or higher) under a guarded step to bound decompressed
  shader chunk memory (`android.graphics.shader_chunks`).
- The low-memory callback only signals the main thread. Release the closed
  Collection catalog on receipt and retry before a deferred unload.
  Coalesce requests through playback, End-of-Run, open panels and the 30 s
  cooldown. Clear the request after calling Resources.UnloadUnusedAssets on
  the first eligible frame.
- `[Graphics] RenderScale` caps URP scale per axis (80/67/50%), subject to
  a monotonic 2.07M-pixel (1920×1080) 3D render budget cap on high-res and
  foldable displays (floor 0.5, leaving 1080p phones at their native 0.75)
  and `MobilePowerPolicy.ResolveRenderScale` for Battery Saver and thermal
  tiers. Sub-native scales use `UpscalingFilterSelection.Linear`.
  URP MSAA is capped to 1× and real-time main/additional/soft shadows are
  disabled (`shadowDistance=0`, shadowmap 256, cascades 1). Recheck each
  second, preserve native reductions and restore owned fields on asset swap
  or shutdown. Screen Space Overlay stays native. Inspect
  `android.render_scale.quality_probe`.
- `AndroidCombatStatus` uses CombatStarted/CombatEnded and
  FinalBlowSlowDownController.Process. First frame zero, then 50 ms/frame.
  Native pause stops delivery, speed changes cadence. Touch controls pause
  and speed. Disabling `[CombatStatusBar] Enabled` (default on) or changing
  scene releases only BPP pauses. Scene reset preserves speed.

## Cards and panels

### Rental and text

- One `AndroidCardRental` uses CardRentalCore's ledger and per-kind pools.
  Instantiate through AssetLoader with a real nullable AssetScope.Global.
  Current-scope art turns white across lobby/run changes even after SetUp.
  Poll instantiate and setup tasks on ticks. Destroy pools every scene.
  Check card_balanced=true and android.card_rental.released.
- Disable GraphicRaycaster and CanvasGroup raycasts for taps/drags.
  Disable AspectRatioFitter and size root directly. CardPreviewBase.SetUp
  overwrites saved values with tier defaults. Use AndroidNativeCardSetUp
  for creation, post-setup writes and detached inspection text so History
  and Ten-Win values agree with [previews](previews.md).
- AndroidCardTemplateText uses DTOUtils.CreateCard, tier attributes,
  item enchantment, GetCardDescription and BuildCombinedEffectDescription.
  Log failed blocks separately (android.card_text.render_failed). If none
  survive, resolve authored placeholders and drop aura tokens.
- TMP defaults lack named keyword sprites. KeywordSprites.Apply picks the
  loaded asset holding the first icon. Rescan misses once per frame to catch
  later loads. Empty asset in touch.card_text.sprites means a box.
- AndroidGameFont copies the menu version font once. Protect it and both
  badge atlases with DontUnloadUnusedAsset across scene sweeps. Dynamic
  source owns atlas, static copy consults it first. Detach shared material
  and atlas before destruction. Load zh-CN Addressables fallbacks for CJK
  even in English, extending only the copy (android.fonts.fallbacks_ready
  or fallbacks_failed).

### Collection and Ten-Win Builds

- [Collection](collection.md) uses CollectionViewState and CollectionTouchLayout
  for tabs, search, hero, Day, sources, scrollable filters and width-based
  grid. Rent visible cells only. Inspect tiers and enchants. Back dismisses
  inspection then expanded picker. adb shell input text may need soft-keyboard OK.
- AndroidCollectionCatalog waits for GameInstance.IsInitialized (else English).
  Cache per language/session. Pool reads CollectionCatalog cache
  keyed by data and translation ETags, game version and projection CacheVersion,
  or candidate IDs from SQLite cards. Never call GetCardMap (slow
  full decode). On main use GetCardById, which caches one row.
- Budget 33 ms/frame while waiting. Warm one card/frame outside fights and
  replays. Skip warmup if the last frame exceeded both 20 ms and 1.25 frame
  budgets. Save only complete projections with unchanged language, manager
  and manifests. Inspect source, counts
  and p50/p95/max at android.collection.catalog_built. Cached catalogs lack
  templates, so cap grid rentals at 5 ms/frame.
- Ten-Win opens with fresh LiveBuildPanelState over AndroidLiveCardSnapshotReader.
  Pin recommendation and page at right (dense header fallback). Lower board
  defaults to current, cycles stash/shop and retains selection on relayout.
  Rent selected board only, by socket, replacing changed cards. Tap live
  cards to toggle candidates, recommendations to inspect. Back dismisses
  inspection first.
- Composition owns AndroidTenWinBuildCatalog and BuildRecommendationRepository,
  disposing on stop. Warm on first touch frame or panel build. Collection
  warms supporters only. Both reuse desktop parsers,
  URLs, cache names and embedded seeds. Share AndroidSupporterData rotation
  across panels. Rotate on open, show sponsor action until loaded.

### History and [saved replay](capture.md)

- Host owns HistoryPanelState and coordinator. Ghost requires game auth
  and a dedicated ModApiSession (dispose last). AndroidCardTemplateIndex
  answers true until built. On open read only _dbPath on main, then IDs
  from cards on pool. Ghost counts cannot call the manager off main.
- [History](panels.md) shows Runs, Ghost and Favorites with inertial archive
  and battle rails, paging and actions. Empty detail hides boards/actions.
  More holds database/server checks and account link gated by
  BazaarDB upload. No Record (AndroidNoRecording). Favorites use runtime
  replay copies. Confirm delete twice and refuse Seal-protected Runs.
- Use native portraits and Global rank/trophy art with text fallback.
  HistoryBoardProjection marks Heated/Chilled coverage via SocketEffectAttribute.
  Reuse TouchHistoryBoard.Key matches, return all on close, scene change
  or reattachment. Skills dim empty sides. Raise native overlay above
  History with card/tier-only SkillProxyRenderer proxies. Destroy on close.
- Back dismisses note, More, filters, inspection or skills first. Scene
  changes retain History, dialogs and draft, closing rental overlays.
  Combat and replay close History. Coordinator restores selection after
  session ends in active lobby unless cancelled (touch.history.return_cancelled).
- AndroidFullRunReplayRuntime starts from lobby History. FullRunReplayGuard
  suppresses live initialization and capture while two static, argumentless
  BoardManager queries enable the observed board. Strip combat and end-run
  transitions from decoded simulations before playback. Fold intermediate
  steps on jumps and reconcile the board and skills before the landing step.
  Saved PvP pushes ReplayState temporarily. Pop it and rebuild the current
  step before advancing. Back and the HUD close button exit to the lobby,
  where History consumes the pending return.
- AndroidCombatReplayRuntime ticks, guards and listens to Events.StateChanged.
  SavedReplayPlayback leases saved battles throughout playback. AndroidSavedReplayHost
  caches row probes five seconds and cleans up without restoring opening
  state. Online uses Il2CppNetworking.NetworkManager. Desktop private fields
  surface as properties (_gameSimHandler, _baseBoardReference, _handledMessages).
- AndroidReplayBootstrap loads from lobby, spawns via NetMessageProcessor.Handle,
  applies boards to models, fires opening events, pushes ReplayState and calls
  Replay() (android.replay.bootstrap_stage). Raise Events.LoadingScreenFadeOut
  after scenes load. GameScene activates a snapshot muting bus:/SFX until
  that event. Bootstrap skips its usual sender.
- Exit via recap Continue or ReplayState.Exit prefix back to lobby. Keep
  tasks in IL2CPP. FinalizeRunInitialization returns native completed task.
  Track item setup and board spawn tasks unchanged. AndroidReplayGuard counts
  and excludes replay intake from PvP only. No desktop presentation, audio,
  VFX or soundtrack warmers or socket-effect restoration.
- Emulator screenrecord audio is sparse. Launch with
  `QEMU_AUDIO_DRV=wav QEMU_WAV_PATH=<file>` for real-time samples (watch host
  underruns). Music persists through replay. Use MusicPlayer.Stop to isolate SFX.

## Tooltip ordering and ownership

- CardTooltipRenderPatch prepares skill, enchant and upgrade on contents
  entry. Bind only admitted primary renders. After RenderCardUI and bilingual
  title, read completed slots to avoid by-ref TooltipSegment lists. Skip
  socket effects and legend-only views (stale pooled labels). Append package
  then encounter to last populated slot only. Fit skill and enchant to final
  slot, restoring pooled minimum heights. Finalizer clears state and returns
  lease even on failure before HandleTooltip placement.
- `[Touch] UpgradePreview` replaces Shift. Leave native pedestal previews
  alone. Project every affected token and cooldown with UpgradePreviewValueMath
  and aura multipliers. NextTierHasAttribute misses indirect changes such as
  Sea Shell Custom_0. Release BPP holds on replacement, combat, panel open,
  disable or actual hide. HideCardTooltipController can return early during
  0.25 s transitions (even first open) or locks. Keep holds while
  CurrentCard still matches.
- Pause, settings, reconnect resync and scene loading normally hide first.
  Reconnect stays in scene. Keep SceneLoaded release for transition overlap
  while old controller lives. Compare upgrade_preview_entered/exited.
  Offline Resume from menu exercises Gameplay then automatic menu return.
- Outside combat suppress post-click dismissal for focused pointers inside
  visible switches/expanded effects or presses on mirrored columns (native
  hit test uses old edge). Back clears protection before native input resumes.
- `[EnchantPreview] Mode` OFF/AUTO/ON defaults ON. AUTO filters by offered
  choice, encounter, level-up or pedestal enchants. Hide inline during
  upgrade. Fit rendered height including line-height/size tags. Expanded
  ChipFlow.Definitions measures wraps with body labels. Exclude
  current enchant, lazily merge live current/higher quality numbers.
  Collection renders static cards without run context.
- Detailed Preview adds quest rewards and aggregate missing types. Restore
  native text on disable. Always read SQLite plans on pool for unconditional
  package merchant names. Key plan sidecars by both game and BPP version
  so parser upgrades invalidate old plans. Use EncounterChoicePlanParser
  for package and level_ups JSON. Localize through native tooltips and color keywords.
- Gate choices/random outcomes by day, hero and ownership. Show pinned tier
  or run-mode ItemSkillSpawnTierPercantagesByDay odds for merchants and
  table rewards. Move native next-level strip before passive text for badge
  owner's hero. Data.IsInCombat suppresses additions, ReplayState leaves
  them visible when input returns. `[Touch] PreviewTextSize` defaults to
  75% for encounter/level text, up to 100%.

## Updates and verification

- Check android-aarch64 each MainMenuScene without staging. Reject partial
  adaptations. Match Launch Record code hash against any adaptation (legacy
  top-level game ignored). Otherwise highest greater versionCode across
  sources means store update (no signer), else unsupported. Only adapted
  ManualUpdate (runtime mismatch) enables App download from manifest app.
  Localize label and dim row with reason for pending, failure, current,
  unsupported or store update. Failure never implies current.
- AndroidUpdatePrompt waits two seconds and an uncovered menu. Persist
  product version in android-update-prompt.txt under Data Root. Offer OK
  for game or Download for App. After IsUpdateRequired blocks a run
  and native popup closes, remind once/session to update and restart via App.
- With adb reverse, loopback-only `[Dev] ReleaseManifestPort` serves root,
  `[AndroidDev] BuildCorpusPort` serves `/metrics/v6/builds/latest.json`.
  Both default off (0) and log overrides.
- `[AndroidDev] FrameStats` (default off, read at startup) logs
  `android.frame.stats` every 5 s in every patch mode: loop and rendered FPS,
  p50/p95/p99/worst frame time, frames over 35 ms and hitches over 100 ms.
  Percentiles cover player-loop frames, so idle pacing lowers `rendered_fps`
  alone. App suspension is excluded.
- Run `just mod::android-build` and `just mod::test-core` for both BppAndroidSource
  values (publisher, play) as in mod-android CI.
  `tests/AndroidHost.Tests` checks compiled namespaces, desktop/BepInEx
  isolation, interop and threading IL. AndroidPatchTargetTests verifies
  overloads, bindings, audited handlers, manual login and detours.
- Host tests exercise lifecycle, pump, DELETE composition, Ghost contract,
  capture, evidence, replay, settings, pedestal enums and launch decisions
  against root `../bazaarplusplus-android/contracts/launch-record.v1.json`.
  LiveBuildPanel.Tests, SettingsDockCore.Tests and HistoryTouchLayoutTests
  cover fit, cutouts, 48 dp, chrome, rental and inspection. BundleV6Codec.Net10.Tests
  and RunLoggingPipeline.Net10.Tests must match desktop Run and database
  goldens byte for byte.
- [Device smoke](../../../docs/development.md#android-冒烟) runs locally, one
  device at a time. Toggle via `just mod::android-setting <section> <key> <value>`.
  `just mod::android-smoke enabled` checks injection, hook and feature before
  release. Disabled must fail at hook. Await android.hooks.summary after
  MainMenuScene. Scene loads force one after SceneSummaryDelayMs. Otherwise
  SummaryIntervalMs checks emit only changed counts. Quiet Latest.log is normal.
