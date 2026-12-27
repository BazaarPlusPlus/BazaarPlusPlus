pub(super) use super::http_v1::router;
pub(super) use super::http_v2::v2_router;
use anyhow::Context as _;
use axum::{
    http::{header, HeaderValue},
    response::{IntoResponse, Response},
};
use std::sync::Arc;

pub(super) type FrontendAssets = Arc<dyn Fn(&str) -> Option<Vec<u8>> + Send + Sync>;

pub(super) fn is_allowed_cors_origin(origin: &HeaderValue) -> bool {
    matches!(
        origin.to_str().ok(),
        Some(
            "tauri://localhost"
                | "http://tauri.localhost"
                | "https://tauri.localhost"
                | "http://localhost:14207"
                | "http://127.0.0.1:14207"
        )
    )
}

/// A rendered strip; `no-store` because the saved crop can change its pixels.
pub(super) fn png_response(bytes: Vec<u8>) -> Response {
    (
        [
            (header::CONTENT_TYPE, HeaderValue::from_static("image/png")),
            (header::CACHE_CONTROL, HeaderValue::from_static("no-store")),
        ],
        bytes,
    )
        .into_response()
}

/// SQLite busy waits and file I/O must stay off the Tokio workers that serve Tauri commands.
pub(super) async fn run_record_task<T, F>(task: F) -> anyhow::Result<T>
where
    T: Send + 'static,
    F: FnOnce() -> anyhow::Result<T> + Send + 'static,
{
    tauri::async_runtime::spawn_blocking(task)
        .await
        .context("Overlay record task failed")?
}

#[cfg(test)]
mod tests {
    use super::{is_allowed_cors_origin, HeaderValue};

    #[test]
    fn cors_origin_policy_allows_only_tauri_and_repo_dev_origins() {
        for allowed in [
            "tauri://localhost",
            "http://tauri.localhost",
            "https://tauri.localhost",
            "http://localhost:14207",
            "http://127.0.0.1:14207",
        ] {
            let origin = HeaderValue::from_static(allowed);
            assert!(
                is_allowed_cors_origin(&origin),
                "{allowed} should be allowed"
            );
        }

        for denied in ["https://example.com", "http://localhost:3000", "null"] {
            let origin = HeaderValue::from_static(denied);
            assert!(
                !is_allowed_cors_origin(&origin),
                "{denied} should be denied"
            );
        }
    }
}
