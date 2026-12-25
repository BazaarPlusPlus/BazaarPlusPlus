# Glossary

**Host** — The native app in `app/` starts Unity and forwards scene events.

**Runtime** — UnityFramework embeds Unity, Mono, selective Mono AOT, the IL2CPP bridge and native middleware.

**Shell** — The Unity project in `runtime/engine/shell/` supplies the iOS export and engine registrations.

**GameData** — Read-only player data staged under `build/ios/<target>/GameData` and copied into the application bundle.

**Helper** — Managed diagnostics registered alongside the optional mod in the game's runtime initialization list.
