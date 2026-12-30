use super::{
    history_thumbnails::HistoryThumbnails,
    http,
    overlay_settings::OverlaySettingsStore,
    records::OverlayRecordRepository,
    runtime::{
        StartFuture, StartedStream, StreamInstallation, StreamRuntime, StreamServerAdapter,
        StreamTaskHandle,
    },
    state::{StreamDbStatus, StreamServiceStatus},
    strip,
};
use crate::history::instant::{local_now, timestamp};
use crate::services::paths;
use anyhow::anyhow;
use std::path::Path;
use tokio::{net::TcpListener, sync::oneshot};

const HOST: &str = "127.0.0.1";
const PREFERRED_PORT: u16 = 17654;

pub(super) struct ProductionServer {
    pub(super) thumbnails: HistoryThumbnails,
    pub(super) assets: http::FrontendAssets,
}

impl StreamServerAdapter for ProductionServer {
    fn start(&self, runtime: StreamRuntime, installation: StreamInstallation) -> StartFuture<'_> {
        Box::pin(async move {
            let listener = bind_listener(HOST, PREFERRED_PORT).await?;
            strip::sweep_cache();
            let urls = service_urls();
            let started_at = current_timestamp();
            let active_record_game_path = installation.record_game_path.clone();
            let overlay_record_repository =
                OverlayRecordRepository::new(installation.record_game_path);
            let db = stream_db_status(installation.game_path.as_deref());
            let overlay_settings = OverlaySettingsStore::default();
            let router = http::router(
                overlay_record_repository,
                runtime.clone(),
                self.thumbnails.clone(),
                overlay_settings.clone(),
                paths::overlay_cache_dir(),
            )
            .merge(http::v2_router(
                installation.game_path.clone(),
                paths::card_catalog_dir(),
                runtime,
                overlay_settings,
                self.assets.clone(),
            ));
            let (shutdown_tx, shutdown_rx) = oneshot::channel();

            let join_handle = tauri::async_runtime::spawn(async move {
                let server = axum::serve(listener, router).with_graceful_shutdown(async move {
                    let _ = shutdown_rx.await;
                });

                if let Err(err) = server.await {
                    eprintln!("stream service stopped with error: {err}");
                }
            });

            Ok(StartedStream {
                status: StreamServiceStatus {
                    running: true,
                    host: HOST.to_string(),
                    port: Some(PREFERRED_PORT),
                    overlay_url: Some(urls.overlay_url),
                    settings_url: Some(urls.settings_url),
                    last_error: None,
                    started_at: Some(started_at.clone()),
                    active_from: Some(started_at),
                    active_window_offset: 0,
                    db,
                },
                task: StreamTaskHandle {
                    shutdown: shutdown_tx,
                    join_handle,
                },
                active_installation_path: installation.game_path,
                active_record_game_path,
            })
        })
    }
}

fn stream_db_status(game_path: Option<&Path>) -> StreamDbStatus {
    let Some(game_path) = game_path else {
        return StreamDbStatus::default();
    };
    let database_path = paths::database_path(game_path);
    StreamDbStatus {
        found: database_path.exists(),
    }
}

struct ServiceUrls {
    overlay_url: String,
    settings_url: String,
}

pub(super) fn origin() -> String {
    format!("http://{HOST}:{PREFERRED_PORT}")
}

fn service_urls() -> ServiceUrls {
    let origin = origin();
    ServiceUrls {
        overlay_url: format!("{origin}/overlay"),
        settings_url: format!("{origin}/settings"),
    }
}

async fn bind_listener(host: &str, port: u16) -> anyhow::Result<TcpListener> {
    TcpListener::bind((host, port)).await.map_err(|err| anyhow!("OBS overlay port {port} is unavailable on {host}. Free that port and try again. ({err})"))
}

fn current_timestamp() -> String {
    timestamp(
        local_now().replace_nanosecond(0).expect("zero nanoseconds"),
        false,
    )
}

#[cfg(test)]
mod tests {
    use super::{bind_listener, origin, service_urls, HOST, PREFERRED_PORT};
    use tokio::net::TcpListener;

    #[tokio::test]
    async fn bind_listener_returns_error_when_port_is_occupied() {
        let occupied = TcpListener::bind(("127.0.0.1", 0)).await.unwrap();
        let occupied_port = occupied.local_addr().unwrap().port();

        let error = format!(
            "{:#}",
            bind_listener("127.0.0.1", occupied_port).await.unwrap_err()
        );

        assert!(error.contains("OBS overlay port"));
    }

    #[test]
    fn production_service_urls_remain_stable() {
        assert_eq!(HOST, "127.0.0.1");
        assert_eq!(PREFERRED_PORT, 17654);
        let urls = service_urls();

        assert_eq!(origin(), "http://127.0.0.1:17654");
        assert_eq!(urls.overlay_url, "http://127.0.0.1:17654/overlay");
        assert_eq!(urls.settings_url, "http://127.0.0.1:17654/settings");
    }
}
