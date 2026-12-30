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

#[derive(Clone, Copy)]
pub(super) enum Cors {
    V1,
    V2,
}

impl Cors {
    pub(super) async fn handle(
        self,
        request: axum::extract::Request,
        next: axum::middleware::Next,
    ) -> Response {
        let origin = request
            .headers()
            .get(header::ORIGIN)
            .filter(|v| is_allowed_cors_origin(v))
            .cloned();
        let preflight = request.method() == axum::http::Method::OPTIONS;
        let mut response = if preflight {
            ().into_response()
        } else {
            next.run(request).await
        };
        let headers = response.headers_mut();
        headers.append(header::VARY, HeaderValue::from_static("Origin"));
        if let Some(origin) = origin {
            headers.insert(header::ACCESS_CONTROL_ALLOW_ORIGIN, origin);
            if preflight {
                let (methods, allowed) = match self {
                    Self::V1 => ("GET,POST", "content-type"),
                    Self::V2 => ("GET", "if-none-match"),
                };
                headers.insert(
                    header::ACCESS_CONTROL_ALLOW_METHODS,
                    HeaderValue::from_static(methods),
                );
                headers.insert(
                    header::ACCESS_CONTROL_ALLOW_HEADERS,
                    HeaderValue::from_static(allowed),
                );
            } else if matches!(self, Self::V2) {
                headers.insert(
                    header::ACCESS_CONTROL_EXPOSE_HEADERS,
                    HeaderValue::from_static("etag"),
                );
            }
        }
        response
    }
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

    #[tokio::test]
    async fn v1_preflight_varies_by_origin() {
        use axum::{
            body::Body,
            http::{header, Request},
            middleware,
            routing::get,
            Router,
        };
        use tower::ServiceExt as _;
        let app = Router::new()
            .route("/", get(|| async {}))
            .layer(middleware::from_fn(|req, next| {
                super::Cors::V1.handle(req, next)
            }));
        for (origin, allowed) in [("tauri://localhost", true), ("https://example.com", false)] {
            let request = Request::builder()
                .method("OPTIONS")
                .uri("/")
                .header(header::ORIGIN, origin)
                .header(header::ACCESS_CONTROL_REQUEST_METHOD, "POST")
                .header(header::ACCESS_CONTROL_REQUEST_HEADERS, "content-type")
                .body(Body::empty())
                .unwrap();
            let response = app.clone().oneshot(request).await.unwrap();
            let headers = response.headers();
            assert_eq!(headers[header::VARY], "Origin");
            if allowed {
                assert_eq!(headers[header::ACCESS_CONTROL_ALLOW_ORIGIN], origin);
                assert_eq!(headers[header::ACCESS_CONTROL_ALLOW_METHODS], "GET,POST");
                assert_eq!(
                    headers[header::ACCESS_CONTROL_ALLOW_HEADERS],
                    "content-type"
                );
            } else {
                assert!(!headers.contains_key(header::ACCESS_CONTROL_ALLOW_ORIGIN));
            }
        }
    }
}
