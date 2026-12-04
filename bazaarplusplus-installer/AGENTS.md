# AGENTS.md

Tauri desktop installer. Topics:
- [Architecture](docs/architecture.md) · [Frontend](docs/frontend-architecture.md) · [Install & reset](docs/install-reset.md) · [History & storage](docs/history-storage.md) · [Stream service](docs/stream-service.md) · [Updater](docs/updater.md) · [Release](docs/release.md) · [Decisions](docs/adr/)

Bare `cargo test` needs `TAURI_CONFIG='{"bundle":{"resources":[]}}'`. Stream HTTP handlers run SQLite/FS access via `run_record_task`.
