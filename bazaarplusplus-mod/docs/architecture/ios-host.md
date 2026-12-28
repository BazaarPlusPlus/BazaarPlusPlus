# iOS Mono Host

The [native app](../../../bazaarplusplus-ios/docs/architecture.md) registers `IosEntry.Start` before the first scene. On `IPhonePlayer` it selects iOS, installs the interpreter method patcher and creates a persistent `IosPlugin`. That component starts, ticks, pauses and stops `DesktopHostRuntime` without BepInEx. It uses the Unity log, keeps `BazaarPlusPlus.cfg` and the Data Root under `Documents/`, and disables self-update. See `Host/Ios/IosEntry.cs`.

## Direct Tempo login

The iOS-only Harmony patches in `Patches/Ios/IosDirectLoginPatches.cs` skip Steam initialization and select `Storefront.Direct`. The SDK reports `ClientPlatform.Macos` for this login. Unity keeps `RuntimePlatform.IPhonePlayer` so the game and the [Mobile UI](mobile-ui.md) retain their touch layouts.

## Graphics

`TouchHudMount` drives the graphics policy from the [settings dock](input-and-settings.md#mobile-graphics). The iOS `[Graphics] FrameRatePriority` string defaults to `30` and `RenderScale` to 67%. Under normal power, `Smooth60` and `Game` wait for 15 seconds of idle time in a run or 5 seconds on static screens before reducing the render rate, with a 30 FPS floor. Low Power Mode has its own pacing.

Once the game's performance controller is initialized and adaptive performance is inactive, the host holds `DynamicFrameCapping` and `DynamicScaleResolution` off. This keeps the game from overriding the frame target or resizing Metal buffers alongside URP render scaling. The host restores the saved flags on teardown.

`IosQualityOverrides` disables MSAA, shadows, and URP `ScreenSpaceAmbientOcclusion` renderer features in Unity quality settings and the active URP asset (eliminating SSAO's full-resolution DepthNormal prepass and multi-pass blur), and sets `QualitySettings.globalTextureMipmapLimit` to at least `1` (halving mipmapped VFX/projectile texture dimensions without affecting non-mipmapped UI or card art), while preserving HDR, opaque, and depth textures. When iOS runs at a sub-native render scale, `TouchGraphics` selects hardware bilinear (`Linear`) upscaling on the active URP asset—avoiding both multi-pass FSR 1.0 fragment overhead at native resolution and URP `Auto`'s nearest-neighbor (`Point`) fallback at exact half-scale on even-dimension displays. `TouchMemoryPressureHandler` releases closed speculative caches and invokes rate-limited `Resources.UnloadUnusedAssets()` on low-memory callbacks and when exiting a run back to the main menu (never during active combat/replay). The host restores the previous asset on replacement and the active settings on disposal.
