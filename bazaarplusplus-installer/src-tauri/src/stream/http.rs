use super::history_thumbnails::{self, HistoryThumbnails};
use super::overlay_settings::{
    validate_crop_settings, OverlayCropSettings, OverlaySettingsStore, StreamOverlayVersion,
};
use super::records::{NoRecordInstallation, OverlayRecordRepository};
use super::runtime::StreamRuntime;
use super::strip::{render_strip, SourcePaths, StripRequest};
use crate::services::game_process::{GameProcessProbe, SystemGameProcessProbe};
use anyhow::Context as _;
use axum::http::StatusCode;
use axum::{
    extract::{Path, Query, State},
    http::{header, HeaderValue, Method},
    response::{Html, IntoResponse, Response},
    routing::get,
    Json, Router,
};
use include_dir::{include_dir, Dir};
use serde::Deserialize;
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};
use std::{
    borrow::Cow,
    path::{Path as FsPath, PathBuf},
};
use tower_http::cors::{AllowOrigin, CorsLayer};

const OVERLAY_HTML: &str = include_str!("../../resources/stream/overlay.html");
const OVERLAY_CSS: &str = include_str!("../../resources/stream/overlay.css");
const OVERLAY_JS: &str = include_str!("../../resources/stream/overlay.js");
const SETTINGS_HTML: &str = include_str!("../../resources/stream/settings.html");
const SETTINGS_CSS: &str = include_str!("../../resources/stream/settings.css");
const SETTINGS_JS: &str = include_str!("../../resources/stream/settings.js");
static BADGES_DIR: Dir<'_> = include_dir!("$CARGO_MANIFEST_DIR/resources/stream/badges");
const CINZEL_FONT: &[u8] = include_bytes!("../../resources/stream/fonts/cinzel-latin.woff2");
const OVERLAY_ROUTE: &str = "/overlay";
const OVERLAY_V1_ROUTE: &str = "/overlay/v1";
const OVERLAY_V2_ROUTE: &str = "/overlay/v2";
const SETTINGS_ROUTE: &str = "/settings";
const LATEST_RECORD_ROUTE: &str = "/api/stream/records/latest";
const RECORD_LIST_ROUTE: &str = "/api/stream/records";
const CROP_CONFIG_ROUTE: &str = "/api/overlay/crop-config";
const STRIP_IMAGE_ROUTE: &str = "/images/{record_id}/strip";
const RECORD_IMAGE_ROUTE: &str = "/images/{record_id}";
const OVERLAY_CSS_ROUTE: &str = "/assets/overlay.css";
const OVERLAY_JS_ROUTE: &str = "/assets/overlay.js";
const SETTINGS_CSS_ROUTE: &str = "/assets/settings.css";
const SETTINGS_JS_ROUTE: &str = "/assets/settings.js";
const BADGE_ROUTE: &str = "/assets/badges/{category}/{file_name}";
const CINZEL_FONT_ROUTE: &str = "/assets/fonts/cinzel-latin.woff2";
/// The body of a record route's 404 when the service has no record
/// installation; `overlay.js` shows its own copy for it.
const NO_RECORD_INSTALLATION: &str = "no_record_installation";

#[derive(Clone)]
struct HttpAppState {
    overlay_records: OverlayRecordRepository,
    runtime: StreamRuntime,
    overlay_settings: OverlaySettingsStore,
    cache_directory: PathBuf,
    strip_sources: SourcePaths,
}

#[derive(Debug, Deserialize)]
struct LatestRecordQuery {
    offset: Option<usize>,
    from: Option<String>,
}

#[derive(Debug, Deserialize)]
struct RecordListQuery {
    limit: Option<usize>,
    from: Option<String>,
}

#[derive(Debug, Deserialize)]
struct SaveCropConfigRequest {
    crop: OverlayCropSettings,
}

#[derive(Debug, Deserialize)]
struct StripPreviewQuery {
    left: Option<f64>,
    top: Option<f64>,
    width: Option<f64>,
    height: Option<f64>,
    preview: Option<bool>,
}

pub(super) fn router(
    overlay_records: OverlayRecordRepository,
    runtime: StreamRuntime,
    history_thumbnails: HistoryThumbnails,
    overlay_settings: OverlaySettingsStore,
    cache_directory: PathBuf,
) -> Router {
    let cors = CorsLayer::new()
        .allow_origin(AllowOrigin::predicate(|origin, _| {
            is_allowed_cors_origin(origin)
        }))
        .allow_methods([Method::GET, Method::POST])
        .allow_headers([header::CONTENT_TYPE]);

    let history_thumbnails = history_thumbnails::router(
        history_thumbnails,
        overlay_settings.clone(),
        cache_directory.clone(),
    );

    Router::new()
        .route(OVERLAY_V1_ROUTE, get(overlay_page))
        .route(SETTINGS_ROUTE, get(settings_page))
        .route(LATEST_RECORD_ROUTE, get(latest_record))
        .route(RECORD_LIST_ROUTE, get(record_list))
        .route(
            CROP_CONFIG_ROUTE,
            get(get_crop_config).post(save_crop_config),
        )
        .route(STRIP_IMAGE_ROUTE, get(record_strip_image))
        .route(RECORD_IMAGE_ROUTE, get(record_image))
        .route(OVERLAY_CSS_ROUTE, get(overlay_css))
        .route(OVERLAY_JS_ROUTE, get(overlay_js))
        .route(SETTINGS_CSS_ROUTE, get(settings_css))
        .route(SETTINGS_JS_ROUTE, get(settings_js))
        .route(BADGE_ROUTE, get(badge_asset))
        .route(CINZEL_FONT_ROUTE, get(cinzel_font))
        .with_state(HttpAppState {
            overlay_records,
            runtime,
            overlay_settings,
            cache_directory,
            strip_sources: SourcePaths::default(),
        })
        .merge(history_thumbnails)
        .layer(cors)
}

pub(super) type FrontendAssets = Arc<dyn Fn(&str) -> Option<Vec<u8>> + Send + Sync>;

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

fn is_allowed_cors_origin(origin: &HeaderValue) -> bool {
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

#[cfg(any(debug_assertions, test))]
fn overlay_asset_path(file_name: &str) -> PathBuf {
    FsPath::new(env!("CARGO_MANIFEST_DIR"))
        .join("resources")
        .join("stream")
        .join(file_name)
}

#[cfg(debug_assertions)]
fn badge_asset_path(category: &str, file_name: &str) -> PathBuf {
    FsPath::new(env!("CARGO_MANIFEST_DIR"))
        .join("resources")
        .join("stream")
        .join("badges")
        .join(category)
        .join(file_name)
}

/// Release borrows embedded assets to serve them without copying.
async fn load_overlay_asset(_file_name: &str, embedded: &'static str) -> Cow<'static, str> {
    #[cfg(debug_assertions)]
    {
        let path = overlay_asset_path(_file_name);
        let read = move || std::fs::read_to_string(path).map_err(anyhow::Error::from);
        if let Ok(contents) = run_record_task(read).await {
            return Cow::Owned(contents);
        }
    }

    Cow::Borrowed(embedded)
}

async fn overlay_page() -> Html<Cow<'static, str>> {
    Html(load_overlay_asset("overlay.html", OVERLAY_HTML).await)
}

async fn settings_page() -> Html<Cow<'static, str>> {
    Html(load_overlay_asset("settings.html", SETTINGS_HTML).await)
}

async fn latest_record(
    State(app_state): State<HttpAppState>,
    Query(query): Query<LatestRecordQuery>,
) -> Response {
    let offset = query.offset.unwrap_or(0);
    let snapshot = app_state.runtime.snapshot();
    let from = query.from.or(snapshot.active_from);
    let repository = app_state.overlay_records;

    match run_record_task(move || repository.load_record_at_offset(from.as_deref(), offset)).await {
        Ok(record) => Json(record).into_response(),
        Err(error) => record_error_response(&error),
    }
}

async fn record_list(
    State(app_state): State<HttpAppState>,
    Query(query): Query<RecordListQuery>,
) -> Response {
    let limit = query.limit.unwrap_or(20);
    let snapshot = app_state.runtime.snapshot();
    let from = query.from.or(snapshot.active_from);
    let repository = app_state.overlay_records;

    match run_record_task(move || repository.load_record_list(from.as_deref(), Some(limit))).await {
        Ok(records) => Json(records).into_response(),
        Err(error) => record_error_response(&error),
    }
}

fn record_error_response(error: &anyhow::Error) -> Response {
    if error.is::<NoRecordInstallation>() {
        return (StatusCode::NOT_FOUND, NO_RECORD_INSTALLATION).into_response();
    }
    (
        StatusCode::INTERNAL_SERVER_ERROR,
        crate::problem::error_diagnostic(error),
    )
        .into_response()
}

async fn get_crop_config(State(app_state): State<HttpAppState>) -> Response {
    let settings = app_state.overlay_settings;
    match run_record_task(move || settings.load_payload()).await {
        Ok(payload) => Json(payload).into_response(),
        Err(error) => (
            StatusCode::INTERNAL_SERVER_ERROR,
            crate::problem::error_diagnostic(&error),
        )
            .into_response(),
    }
}

async fn save_crop_config(
    State(app_state): State<HttpAppState>,
    Json(request): Json<SaveCropConfigRequest>,
) -> Response {
    let settings = app_state.overlay_settings;
    match run_record_task(move || settings.save(request.crop)).await {
        Ok(payload) => Json(payload).into_response(),
        Err(error) => (
            StatusCode::BAD_REQUEST,
            crate::problem::error_diagnostic(&error),
        )
            .into_response(),
    }
}

async fn record_image(
    Path(record_id): Path<String>,
    State(app_state): State<HttpAppState>,
) -> Response {
    let repository = app_state.overlay_records;
    let (path, bytes) = match run_record_task(move || repository.load_image(&record_id)).await {
        Ok(Some(value)) => value,
        Ok(None) => return StatusCode::NOT_FOUND.into_response(),
        Err(error) => return record_error_response(&error),
    };

    let content_type = detect_content_type(&path);

    (
        [(
            header::CONTENT_TYPE,
            HeaderValue::from_str(content_type)
                .unwrap_or_else(|_| HeaderValue::from_static("application/octet-stream")),
        )],
        bytes,
    )
        .into_response()
}

async fn record_strip_image(
    Path(record_id): Path<String>,
    Query(query): Query<StripPreviewQuery>,
    State(app_state): State<HttpAppState>,
) -> Response {
    let crop = match requested_strip_crop(&query) {
        Ok(crop) => crop,
        Err(error) => {
            return (
                StatusCode::BAD_REQUEST,
                crate::problem::error_diagnostic(&error),
            )
                .into_response()
        }
    };
    let request = StripRequest {
        record_id,
        crop,
        preview: query.preview.unwrap_or(false),
    };
    let records = app_state.overlay_records;
    let settings = app_state.overlay_settings;
    let cache_root = app_state.cache_directory;
    let sources = app_state.strip_sources;

    match run_record_task(move || {
        render_strip(&records, &settings, &sources, &cache_root, &request)
    })
    .await
    {
        Ok(Some(bytes)) => png_response(bytes),
        Ok(None) => StatusCode::NOT_FOUND.into_response(),
        Err(error) => (
            StatusCode::INTERNAL_SERVER_ERROR,
            crate::problem::error_diagnostic(&error),
        )
            .into_response(),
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

fn requested_strip_crop(query: &StripPreviewQuery) -> anyhow::Result<Option<OverlayCropSettings>> {
    if query.left.is_none()
        && query.top.is_none()
        && query.width.is_none()
        && query.height.is_none()
    {
        return Ok(None);
    }

    let defaults = OverlayCropSettings::default();
    validate_crop_settings(OverlayCropSettings {
        left: query.left.unwrap_or(defaults.left),
        top: query.top.unwrap_or(defaults.top),
        width: query.width.unwrap_or(defaults.width),
        height: query.height.unwrap_or(defaults.height),
    })
    .map(Some)
}

fn detect_content_type(path: &FsPath) -> &'static str {
    match path
        .extension()
        .and_then(|ext| ext.to_str())
        .map(str::to_ascii_lowercase)
        .as_deref()
    {
        Some("png") => "image/png",
        Some("jpg" | "jpeg") => "image/jpeg",
        Some("webp") => "image/webp",
        _ => "application/octet-stream",
    }
}

async fn overlay_css() -> Response {
    (
        [(
            header::CONTENT_TYPE,
            HeaderValue::from_static("text/css; charset=utf-8"),
        )],
        load_overlay_asset("overlay.css", OVERLAY_CSS).await,
    )
        .into_response()
}

async fn overlay_js() -> Response {
    (
        [(
            header::CONTENT_TYPE,
            HeaderValue::from_static("application/javascript; charset=utf-8"),
        )],
        load_overlay_asset("overlay.js", OVERLAY_JS).await,
    )
        .into_response()
}

async fn settings_css() -> Response {
    (
        [(
            header::CONTENT_TYPE,
            HeaderValue::from_static("text/css; charset=utf-8"),
        )],
        load_overlay_asset("settings.css", SETTINGS_CSS).await,
    )
        .into_response()
}

async fn settings_js() -> Response {
    (
        [(
            header::CONTENT_TYPE,
            HeaderValue::from_static("application/javascript; charset=utf-8"),
        )],
        load_overlay_asset("settings.js", SETTINGS_JS).await,
    )
        .into_response()
}

async fn cinzel_font() -> Response {
    (
        [
            (header::CONTENT_TYPE, HeaderValue::from_static("font/woff2")),
            (
                header::CACHE_CONTROL,
                HeaderValue::from_static("public, max-age=31536000, immutable"),
            ),
        ],
        CINZEL_FONT,
    )
        .into_response()
}

async fn badge_asset(Path((category, file_name)): Path<(String, String)>) -> Response {
    if !file_name.ends_with(".svg") {
        return StatusCode::NOT_FOUND.into_response();
    }

    #[cfg(debug_assertions)]
    {
        let path = badge_asset_path(&category, &file_name);
        let read = move || std::fs::read(path).map_err(anyhow::Error::from);
        if let Ok(bytes) = run_record_task(read).await {
            return (
                [(
                    header::CONTENT_TYPE,
                    HeaderValue::from_static("image/svg+xml; charset=utf-8"),
                )],
                bytes,
            )
                .into_response();
        }
    }

    let relative = format!("{category}/{file_name}");
    match BADGES_DIR.get_file(&relative) {
        Some(file) => (
            [(
                header::CONTENT_TYPE,
                HeaderValue::from_static("image/svg+xml; charset=utf-8"),
            )],
            file.contents(),
        )
            .into_response(),
        None => StatusCode::NOT_FOUND.into_response(),
    }
}

#[cfg(test)]
mod tests {
    use super::{
        history_thumbnails, router, HistoryThumbnails, OverlayRecordRepository,
        OverlaySettingsStore, StreamRuntime,
    };
    use super::{
        is_allowed_cors_origin, BADGES_DIR, BADGE_ROUTE, CINZEL_FONT, CINZEL_FONT_ROUTE,
        CROP_CONFIG_ROUTE, LATEST_RECORD_ROUTE, OVERLAY_CSS, OVERLAY_CSS_ROUTE, OVERLAY_JS_ROUTE,
        OVERLAY_ROUTE, RECORD_IMAGE_ROUTE, RECORD_LIST_ROUTE, SETTINGS_CSS_ROUTE,
        SETTINGS_JS_ROUTE, SETTINGS_ROUTE, STRIP_IMAGE_ROUTE,
    };
    use axum::http::HeaderValue;

    #[tokio::test]
    async fn record_routes_report_a_missing_record_installation() {
        use tower::ServiceExt;
        let temp = tempfile::tempdir().unwrap();
        let app = router(
            OverlayRecordRepository::new(None),
            StreamRuntime::default(),
            HistoryThumbnails::default(),
            OverlaySettingsStore::new(temp.path().join("settings.json")),
            temp.path().join("cache"),
        );

        for uri in [RECORD_LIST_ROUTE, LATEST_RECORD_ROUTE, "/images/shot-1"] {
            let response = app
                .clone()
                .oneshot(
                    axum::http::Request::builder()
                        .uri(uri)
                        .body(axum::body::Body::empty())
                        .unwrap(),
                )
                .await
                .unwrap();
            assert_eq!(
                response.status(),
                axum::http::StatusCode::NOT_FOUND,
                "{uri}"
            );
            let body = axum::body::to_bytes(response.into_body(), 1024)
                .await
                .unwrap();
            assert_eq!(&body[..], b"no_record_installation", "{uri}");
        }
    }

    #[test]
    fn embedded_badge_assets_are_complete_for_every_hero() {
        for hero_key in [
            "van", "pyg", "doo", "mak", "jul", "kar", "ste", "dra", "unk",
        ] {
            for path in [
                format!("heroes/hero-{hero_key}.svg"),
                format!("herohalf/herohalf-{hero_key}.svg"),
            ] {
                assert!(BADGES_DIR.get_file(&path).is_some(), "missing {path}");
            }

            for battle_count in 0..=20 {
                let path = format!("info/info-{hero_key}-{battle_count}.svg");
                assert!(BADGES_DIR.get_file(&path).is_some(), "missing {path}");
            }
        }
    }

    #[test]
    fn production_routes_remain_stable() {
        assert_eq!(
            [
                OVERLAY_ROUTE,
                SETTINGS_ROUTE,
                LATEST_RECORD_ROUTE,
                RECORD_LIST_ROUTE,
                CROP_CONFIG_ROUTE,
                STRIP_IMAGE_ROUTE,
                history_thumbnails::ROUTE,
                RECORD_IMAGE_ROUTE,
                OVERLAY_CSS_ROUTE,
                OVERLAY_JS_ROUTE,
                SETTINGS_CSS_ROUTE,
                SETTINGS_JS_ROUTE,
                BADGE_ROUTE,
                CINZEL_FONT_ROUTE,
            ],
            [
                "/overlay",
                "/settings",
                "/api/stream/records/latest",
                "/api/stream/records",
                "/api/overlay/crop-config",
                "/images/{record_id}/strip",
                "/history/{source}/images/{screenshot_id}/strip",
                "/images/{record_id}",
                "/assets/overlay.css",
                "/assets/overlay.js",
                "/assets/settings.css",
                "/assets/settings.js",
                "/assets/badges/{category}/{file_name}",
                "/assets/fonts/cinzel-latin.woff2",
            ]
        );
    }

    #[test]
    fn overlay_css_font_url_resolves_to_a_served_route() {
        assert!(
            OVERLAY_CSS.contains(&format!("url('{CINZEL_FONT_ROUTE}')")),
            "overlay.css must load the brand face from the route the server exposes"
        );
        assert_eq!(
            &CINZEL_FONT[..4],
            b"wOF2",
            "the embedded brand face must be a woff2 payload"
        );
    }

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

    fn locked_screenshot_fixture(game_path: &std::path::Path) -> rusqlite::Connection {
        let screenshots = crate::services::paths::screenshots_dir(game_path);
        std::fs::create_dir_all(&screenshots).unwrap();
        image::RgbaImage::from_pixel(64, 32, image::Rgba([20, 80, 160, 255]))
            .save(screenshots.join("shot.png"))
            .unwrap();
        // The default rollback journal lets an exclusive lock block readers, as a
        // game write or checkpoint can.
        let connection =
            rusqlite::Connection::open(crate::services::paths::database_path(game_path)).unwrap();
        crate::history::mod_schema::create_mod_schema(&connection);
        connection
            .execute_batch(
                "insert into run_screenshots (
                    screenshot_id, capture_source, image_relative_path, hero_name,
                    captured_utc_offset_minutes, captured_at_ms, victories_at_capture, day
                ) values (
                    'shot-1', 'end_of_run_auto', 'shot.png', 'Vanessa',
                    0, 1788220800000, 10, 10
                );
                begin exclusive;",
            )
            .unwrap();
        connection
    }

    #[tokio::test]
    async fn strip_requests_leave_the_async_runtime_free_while_the_database_is_locked() {
        use tower::ServiceExt;
        let temp = tempfile::tempdir().unwrap();
        let game_path = temp.path().join("game");
        let lock = locked_screenshot_fixture(&game_path);
        let thumbnails = HistoryThumbnails::default();
        let thumbnail_url = history_thumbnails::url(thumbnails.register(&game_path), "shot-1");
        let app = router(
            OverlayRecordRepository::new(Some(game_path)),
            StreamRuntime::default(),
            thumbnails,
            OverlaySettingsStore::new(temp.path().join("settings.json")),
            temp.path().join("cache"),
        );
        let requests = [
            "/images/shot-1/strip".to_string(),
            thumbnail_url.replace("http://127.0.0.1:17654", ""),
            "/images/shot-1/strip?preview=true&left=0.1".to_string(),
        ]
        .map(|uri| {
            tokio::spawn(
                app.clone().oneshot(
                    axum::http::Request::builder()
                        .uri(uri)
                        .body(axum::body::Body::empty())
                        .unwrap(),
                ),
            )
        });

        // This current-thread runtime is the only worker: the ticker advances
        // only if every pending strip request has yielded it.
        let started = std::time::Instant::now();
        for _ in 0..32 {
            tokio::task::yield_now().await;
        }
        assert!(
            started.elapsed() < std::time::Duration::from_millis(500),
            "ticker stalled for {:?}",
            started.elapsed()
        );
        assert!(requests.iter().all(|request| !request.is_finished()));

        drop(lock);
        for request in requests {
            let response = request.await.unwrap().unwrap();
            let status = response.status();
            let headers = response.headers().clone();
            let body = axum::body::to_bytes(response.into_body(), 1024 * 1024)
                .await
                .unwrap();
            assert_eq!(
                status,
                axum::http::StatusCode::OK,
                "{}",
                String::from_utf8_lossy(&body)
            );
            assert_eq!(headers["content-type"], "image/png");
            assert_eq!(headers["cache-control"], "no-store");
            image::load_from_memory(&body).unwrap();
        }
    }

    /// Opening a FIFO blocks until the other end opens, so the settings file
    /// stalls whichever thread reads or writes it until `serve` runs.
    #[cfg(unix)]
    fn blocking_settings_file(
        path: &std::path::Path,
        serve: impl FnOnce(&std::path::Path) + Send + 'static,
    ) -> std::sync::mpsc::Sender<()> {
        let status = std::process::Command::new("mkfifo")
            .arg(path)
            .status()
            .unwrap();
        assert!(status.success());
        let (release, released) = std::sync::mpsc::channel();
        let path = path.to_path_buf();
        std::thread::spawn(move || {
            // Serves anyway after the timeout, so a handler that blocks the
            // runtime fails the ticker assertion instead of hanging the test.
            let _ = released.recv_timeout(std::time::Duration::from_secs(2));
            serve(&path);
        });
        release
    }

    #[cfg(unix)]
    async fn assert_request_leaves_the_async_runtime_free(
        app: axum::Router,
        request: axum::http::Request<axum::body::Body>,
        release: std::sync::mpsc::Sender<()>,
    ) -> (axum::http::StatusCode, serde_json::Value) {
        use tower::ServiceExt;
        let request = tokio::spawn(app.oneshot(request));

        // This current-thread runtime is the only worker: the ticker advances
        // only if the pending request has yielded it.
        let started = std::time::Instant::now();
        for _ in 0..32 {
            tokio::task::yield_now().await;
        }
        assert!(
            started.elapsed() < std::time::Duration::from_millis(500),
            "ticker stalled for {:?}",
            started.elapsed()
        );
        assert!(!request.is_finished());

        release.send(()).unwrap();
        let response = request.await.unwrap().unwrap();
        let status = response.status();
        let body = axum::body::to_bytes(response.into_body(), 1024 * 1024)
            .await
            .unwrap();
        (status, serde_json::from_slice(&body).unwrap())
    }

    #[cfg(unix)]
    #[tokio::test]
    async fn crop_config_requests_leave_the_async_runtime_free_while_the_settings_file_blocks() {
        use std::io::{Read, Write};
        let temp = tempfile::tempdir().unwrap();
        let settings_path = temp.path().join("settings.json");
        let app = router(
            OverlayRecordRepository::new(None),
            StreamRuntime::default(),
            HistoryThumbnails::default(),
            OverlaySettingsStore::new(settings_path.clone()),
            temp.path().join("cache"),
        );
        let saved = serde_json::json!({
            "v": 4,
            "crop": { "left": 0.1, "top": 0.2, "width": 0.3, "height": 0.4 },
            "display_mode": "hero"
        });

        let document = saved.to_string();
        let release = blocking_settings_file(&settings_path, move |path| {
            let mut writer = std::fs::OpenOptions::new().write(true).open(path).unwrap();
            writer.write_all(document.as_bytes()).unwrap();
        });
        let (status, payload) = assert_request_leaves_the_async_runtime_free(
            app.clone(),
            axum::http::Request::builder()
                .uri(CROP_CONFIG_ROUTE)
                .body(axum::body::Body::empty())
                .unwrap(),
            release,
        )
        .await;
        assert_eq!(status, axum::http::StatusCode::OK);
        assert_eq!(
            payload["crop"],
            serde_json::json!({ "left": 0.1, "top": 0.2, "width": 0.3, "height": 0.4 })
        );
        assert_eq!(payload["display_mode"], "hero");

        std::fs::remove_file(&settings_path).unwrap();
        let (written_tx, written_rx) = std::sync::mpsc::channel();
        let release = blocking_settings_file(&settings_path, move |path| {
            drop(std::fs::OpenOptions::new().write(true).open(path).unwrap());
            let mut written = String::new();
            std::fs::File::open(path)
                .unwrap()
                .read_to_string(&mut written)
                .unwrap();
            written_tx.send(written).unwrap();
        });
        let (status, payload) = assert_request_leaves_the_async_runtime_free(
            app,
            axum::http::Request::builder()
                .method("POST")
                .uri(CROP_CONFIG_ROUTE)
                .header("content-type", "application/json")
                .body(axum::body::Body::from(
                    r#"{"crop":{"left":0.25,"top":0.25,"width":0.5,"height":0.5}}"#,
                ))
                .unwrap(),
            release,
        )
        .await;
        assert_eq!(status, axum::http::StatusCode::OK);
        assert_eq!(
            payload["crop"],
            serde_json::json!({ "left": 0.25, "top": 0.25, "width": 0.5, "height": 0.5 })
        );
        let written: serde_json::Value = serde_json::from_str(&written_rx.recv().unwrap()).unwrap();
        assert_eq!(written["crop"], payload["crop"]);
        assert_eq!(written["display_mode"], "current");
    }
}

#[cfg(test)]
mod v2_tests {
    use super::*;
    use axum::{
        body::{to_bytes, Body},
        http::Request,
    };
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
            (OVERLAY_V2_ROUTE, "text/html"),
            (OVERLAY_V1_ROUTE, "text/html"),
            ("/assets/overlay-v2-ab.js", "application/javascript"),
            ("/assets/shared-ab.css", "text/css"),
            ("/card-catalog/index.json", "application/json"),
            (OVERLAY_ROUTE, "text/html"),
            (OVERLAY_JS_ROUTE, "application/javascript"),
            (SETTINGS_JS_ROUTE, "application/javascript"),
            (OVERLAY_CSS_ROUTE, "text/css"),
            (SETTINGS_CSS_ROUTE, "text/css"),
            (CINZEL_FONT_ROUTE, "font/woff2"),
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

        // Default: /overlay serves v2, /overlay/v1 serves v1, /overlay/v2 serves v2
        assert!(body_of(OVERLAY_ROUTE).await.contains("v2-marker"));
        assert!(body_of(OVERLAY_V1_ROUTE)
            .await
            .contains("/assets/overlay.js"));
        assert!(body_of(OVERLAY_V2_ROUTE).await.contains("v2-marker"));

        // Switch to v1: /overlay now serves v1, while /overlay/v2 stays pinned to v2
        settings
            .save_overlay_version(StreamOverlayVersion::V1)
            .unwrap();
        assert!(body_of(OVERLAY_ROUTE).await.contains("/assets/overlay.js"));
        assert!(body_of(OVERLAY_V1_ROUTE)
            .await
            .contains("/assets/overlay.js"));
        assert!(body_of(OVERLAY_V2_ROUTE).await.contains("v2-marker"));
    }
}
