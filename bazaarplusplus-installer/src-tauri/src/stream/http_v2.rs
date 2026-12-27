use super::http::{is_allowed_cors_origin, run_record_task, FrontendAssets};
use super::http_v1::overlay_page;
use super::overlay_settings::{OverlaySettingsStore, StreamOverlayVersion};
use super::runtime::StreamRuntime;
use crate::services::game_process::{GameProcessProbe, SystemGameProcessProbe};
use axum::{
    extract::{Path, State},
    http::{header, HeaderValue, Method, StatusCode},
    response::{IntoResponse, Response},
    routing::get,
    Router,
};
use std::path::PathBuf;
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};
use tower_http::cors::{AllowOrigin, CorsLayer};

const OVERLAY_ROUTE: &str = "/overlay";
const OVERLAY_V2_ROUTE: &str = "/overlay/v2";
const GAME_RUNNING_CACHE_TTL: Duration = Duration::from_secs(2);

#[derive(Clone)]
struct V2HttpState {
    game: Option<PathBuf>,
    catalog: PathBuf,
    runtime: StreamRuntime,
    overlay_settings: OverlaySettingsStore,
    assets: FrontendAssets,
    cache: Arc<Mutex<super::v2::SnapshotCache>>,
    game_running_cache: Arc<Mutex<Option<(Instant, bool)>>>,
}

impl V2HttpState {
    fn is_game_running(&self) -> bool {
        let Some(game) = self.game.as_deref() else {
            return false;
        };
        let now = Instant::now();
        if let Ok(guard) = self.game_running_cache.lock() {
            if let Some((checked_at, running)) = *guard {
                if now.duration_since(checked_at) < GAME_RUNNING_CACHE_TTL {
                    return running;
                }
            }
        }
        let running = SystemGameProcessProbe.is_running(game).unwrap_or(true);
        if let Ok(mut guard) = self.game_running_cache.lock() {
            *guard = Some((now, running));
        }
        running
    }
}

pub(super) fn v2_router(
    game: Option<PathBuf>,
    catalog: PathBuf,
    runtime: StreamRuntime,
    overlay_settings: OverlaySettingsStore,
    assets: FrontendAssets,
) -> Router {
    let cors = CorsLayer::new()
        .allow_origin(AllowOrigin::predicate(|origin, _| {
            is_allowed_cors_origin(origin)
        }))
        .allow_methods([Method::GET])
        .allow_headers([header::IF_NONE_MATCH])
        .expose_headers([header::ETAG]);
    Router::new()
        .route("/api/overlay/v2/state", get(v2_state).layer(cors))
        .route("/card-catalog/{*path}", get(catalog_asset))
        .route(OVERLAY_ROUTE, get(active_overlay_page))
        .route(OVERLAY_V2_ROUTE, get(v2_page))
        .route("/assets/{*path}", get(v2_asset))
        .with_state(V2HttpState {
            game,
            catalog,
            runtime,
            overlay_settings,
            assets,
            cache: Default::default(),
            game_running_cache: Arc::new(Mutex::new(None)),
        })
}

async fn active_overlay_page(State(state): State<V2HttpState>) -> Response {
    let settings = state.overlay_settings.clone();
    let version = run_record_task(move || Ok(settings.load().unwrap_or_default().overlay_version))
        .await
        .unwrap_or_default();
    if version == StreamOverlayVersion::V2 {
        let assets = state.assets.clone();
        if let Ok(Some(bytes)) = run_record_task(move || Ok(assets("overlay-v2.html"))).await {
            return (
                [
                    (header::CONTENT_TYPE, "text/html; charset=utf-8"),
                    (header::CACHE_CONTROL, "no-store"),
                ],
                bytes,
            )
                .into_response();
        }
    }
    (
        [(header::CACHE_CONTROL, HeaderValue::from_static("no-store"))],
        overlay_page().await,
    )
        .into_response()
}

async fn v2_state(State(state): State<V2HttpState>, headers: axum::http::HeaderMap) -> Response {
    let from = state.runtime.snapshot().active_from;
    let result = run_record_task(move || {
        let settings = state.overlay_settings.load().unwrap_or_default();
        let game_running = state.is_game_running();
        let mut cache = state
            .cache
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        cache.poll(
            super::v2::Poll {
                game: state.game.as_deref(),
                catalog: &state.catalog,
                names: &crate::history::card_names::GameCardNames::installed(),
                from: from.as_deref(),
                settings,
                game_running,
            },
            chrono::Utc::now().timestamp_millis(),
        )
    })
    .await;
    let Ok((bytes, tag)) = result else {
        return StatusCode::SERVICE_UNAVAILABLE.into_response();
    };
    let unchanged = headers
        .get_all(header::IF_NONE_MATCH)
        .iter()
        .filter_map(|value| value.to_str().ok())
        .flat_map(|value| value.split(','))
        .map(str::trim)
        .any(|value| value == "*" || value.trim_start_matches("W/") == tag);
    let headers = [
        (header::ETAG, tag.as_str()),
        (header::CACHE_CONTROL, "no-store"),
    ];
    if unchanged {
        return (StatusCode::NOT_MODIFIED, headers).into_response();
    }
    (headers, [(header::CONTENT_TYPE, "application/json")], bytes).into_response()
}

async fn catalog_asset(State(state): State<V2HttpState>, Path(path): Path<String>) -> Response {
    match run_record_task(move || Ok(crate::card_catalog::serve(&state.catalog, &path))).await {
        Ok(response) => response.map(axum::body::Body::from),
        Err(_) => StatusCode::INTERNAL_SERVER_ERROR.into_response(),
    }
}

async fn v2_page(State(state): State<V2HttpState>) -> Response {
    built_asset(
        state.assets,
        "overlay-v2.html".to_owned(),
        "text/html; charset=utf-8",
    )
    .await
}

async fn v2_asset(State(state): State<V2HttpState>, Path(path): Path<String>) -> Response {
    // Vite writes flat hashed filenames. Never pass path components to the debug filesystem.
    if !path
        .bytes()
        .all(|byte| byte.is_ascii_alphanumeric() || matches!(byte, b'.' | b'-' | b'_'))
    {
        return StatusCode::NOT_FOUND.into_response();
    }
    let mime = match path.rsplit_once('.').map(|(_, ext)| ext) {
        Some("js") => "application/javascript; charset=utf-8",
        Some("css") => "text/css; charset=utf-8",
        Some("woff2") => "font/woff2",
        Some("svg") => "image/svg+xml",
        Some("png") => "image/png",
        Some("webp") => "image/webp",
        Some("json") => "application/json",
        _ => return StatusCode::NOT_FOUND.into_response(),
    };
    built_asset(state.assets, format!("assets/{path}"), mime).await
}

async fn built_asset(assets: FrontendAssets, path: String, mime: &'static str) -> Response {
    match run_record_task(move || Ok(assets(&path))).await {
        Ok(Some(bytes)) => ([(header::CONTENT_TYPE, mime)], bytes).into_response(),
        Ok(None) => StatusCode::NOT_FOUND.into_response(),
        Err(_) => StatusCode::INTERNAL_SERVER_ERROR.into_response(),
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::stream::{
        history_thumbnails::HistoryThumbnails, http::router, records::OverlayRecordRepository,
    };
    use axum::{
        body::{to_bytes, Body},
        http::Request,
    };
    use std::path::Path as FsPath;
    use tower::ServiceExt;

    fn app(dir: &FsPath) -> Router {
        let runtime = StreamRuntime::default();
        let settings = OverlaySettingsStore::new(dir.join("settings.json"));
        router(
            OverlayRecordRepository::new(None),
            runtime.clone(),
            HistoryThumbnails::default(),
            settings.clone(),
            dir.join("cache"),
        )
        .merge(v2_router(
            None,
            dir.to_owned(),
            runtime,
            settings,
            Arc::new(|path| match path {
                "overlay-v2.html" => {
                    Some(br#"<script src="/assets/overlay-v2-ab.js"></script>"#.to_vec())
                }
                "assets/overlay-v2-ab.js" => Some(b"export {}".to_vec()),
                "assets/shared-ab.css" => Some(b"body {}".to_vec()),
                _ => None,
            }),
        ))
    }

    async fn request(app: &Router, uri: &str, tag: &str) -> Response {
        app.clone()
            .oneshot(
                Request::builder()
                    .uri(uri)
                    .header(header::ORIGIN, "http://localhost:14207")
                    .header(header::IF_NONE_MATCH, tag)
                    .body(Body::empty())
                    .unwrap(),
            )
            .await
            .unwrap()
    }

    #[tokio::test]
    async fn state_etag_tracks_response_bytes_and_supports_conditional_get() {
        let dir = tempfile::tempdir().unwrap();
        let app = app(dir.path());
        let uri = "/api/overlay/v2/state";
        let preflight = app
            .clone()
            .oneshot(
                Request::builder()
                    .method(Method::OPTIONS)
                    .uri(uri)
                    .header(header::ORIGIN, "http://localhost:14207")
                    .header(header::ACCESS_CONTROL_REQUEST_METHOD, "GET")
                    .header(header::ACCESS_CONTROL_REQUEST_HEADERS, "if-none-match")
                    .body(Body::empty())
                    .unwrap(),
            )
            .await
            .unwrap();
        assert_eq!(preflight.status(), StatusCode::OK);
        assert_eq!(
            preflight.headers()[header::ACCESS_CONTROL_ALLOW_HEADERS],
            "if-none-match"
        );
        let first = request(&app, uri, "").await;
        assert_eq!(first.status(), StatusCode::OK);
        assert_eq!(first.headers()[header::CACHE_CONTROL], "no-store");
        assert_eq!(
            first.headers()[header::ACCESS_CONTROL_ALLOW_ORIGIN],
            "http://localhost:14207"
        );
        let tag = first.headers()[header::ETAG].to_str().unwrap().to_owned();
        assert_eq!(tag.len(), 66);
        let second = request(&app, uri, &tag).await;
        assert_eq!(second.status(), StatusCode::NOT_MODIFIED);
        assert_eq!(second.headers()[header::ETAG], tag);
        assert!(to_bytes(second.into_body(), 1024).await.unwrap().is_empty());
        std::fs::write(dir.path().join("index.json"), "{}").unwrap();
        std::fs::write(dir.path().join("revision"), "next").unwrap();
        let third = request(&app, uri, &tag).await;
        assert_eq!(third.status(), StatusCode::OK);
        assert_ne!(third.headers()[header::ETAG], tag);
    }

    #[tokio::test]
    async fn catalog_and_vite_assets_coexist_with_every_v1_asset_route() {
        let dir = tempfile::tempdir().unwrap();
        std::fs::write(dir.path().join("index.json"), "{}").unwrap();
        let app = app(dir.path());
        for (uri, mime) in [
            ("/overlay/v2", "text/html"),
            ("/overlay/v1", "text/html"),
            ("/assets/overlay-v2-ab.js", "application/javascript"),
            ("/assets/shared-ab.css", "text/css"),
            ("/card-catalog/index.json", "application/json"),
            ("/overlay", "text/html"),
            ("/assets/overlay.js", "application/javascript"),
            ("/assets/settings.js", "application/javascript"),
            ("/assets/overlay.css", "text/css"),
            ("/assets/settings.css", "text/css"),
            ("/assets/fonts/cinzel-latin.woff2", "font/woff2"),
            ("/assets/badges/heroes/hero-van.svg", "image/svg+xml"),
        ] {
            let response = request(&app, uri, "").await;
            assert_eq!(response.status(), StatusCode::OK, "{uri}");
            assert!(
                response.headers()[header::CONTENT_TYPE]
                    .to_str()
                    .unwrap()
                    .starts_with(mime),
                "{uri}"
            );
            assert!(!to_bytes(response.into_body(), usize::MAX)
                .await
                .unwrap()
                .is_empty());
        }
        for uri in [
            "/assets/missing.js",
            "/assets/%2e%2e%2findex.json",
            "/card-catalog/%2e%2e%2findex.json",
            "/card-catalog/revision",
            "/card-catalog/0123456789abcdef0123.webp",
        ] {
            assert_eq!(
                request(&app, uri, "").await.status(),
                StatusCode::NOT_FOUND,
                "{uri}"
            );
        }
    }

    #[tokio::test]
    async fn root_overlay_route_defaults_to_v2_and_switches_live_to_v1_while_pinned_routes_stay_fixed(
    ) {
        let dir = tempfile::tempdir().unwrap();
        let settings = OverlaySettingsStore::new(dir.path().join("settings.json"));
        let runtime = StreamRuntime::default();
        let app = router(
            OverlayRecordRepository::new(None),
            runtime.clone(),
            HistoryThumbnails::default(),
            settings.clone(),
            dir.path().join("cache"),
        )
        .merge(v2_router(
            None,
            dir.path().to_owned(),
            runtime,
            settings.clone(),
            Arc::new(|path| match path {
                "overlay-v2.html" => Some(b"<!-- v2-marker -->".to_vec()),
                _ => None,
            }),
        ));

        let body_of = |uri: &'static str| {
            let app = app.clone();
            async move {
                let res = request(&app, uri, "").await;
                assert_eq!(res.status(), StatusCode::OK, "{uri}");
                String::from_utf8(
                    to_bytes(res.into_body(), usize::MAX)
                        .await
                        .unwrap()
                        .to_vec(),
                )
                .unwrap()
            }
        };

        assert!(body_of(OVERLAY_ROUTE).await.contains("v2-marker"));
        assert!(body_of("/overlay/v1").await.contains("/assets/overlay.js"));
        assert!(body_of(OVERLAY_V2_ROUTE).await.contains("v2-marker"));

        settings
            .save_overlay_version(StreamOverlayVersion::V1)
            .unwrap();
        assert!(body_of(OVERLAY_ROUTE).await.contains("/assets/overlay.js"));
        assert!(body_of("/overlay/v1").await.contains("/assets/overlay.js"));
        assert!(body_of(OVERLAY_V2_ROUTE).await.contains("v2-marker"));
    }
}
