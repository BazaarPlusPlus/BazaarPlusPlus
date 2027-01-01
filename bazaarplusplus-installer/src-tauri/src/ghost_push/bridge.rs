use super::{
    coordinator::{DesktopSessionSnapshot, GhostPushCoordinator, SessionKind},
    store::TapRecord,
};
use axum::{
    extract::{Request, State},
    http::{header, HeaderMap, StatusCode},
    middleware::{self, Next},
    response::{IntoResponse, Response},
    routing::post,
    Json, Router,
};
use serde::{Deserialize, Serialize};
use std::sync::Arc;

#[derive(Clone)]
struct BridgeState {
    coordinator: Arc<GhostPushCoordinator>,
    expected_token: Arc<String>,
}

#[derive(Debug, Serialize, Deserialize)]
pub struct SessionSyncRequest {
    pub kind: String,
    #[serde(default)]
    pub account_id: Option<String>,
    #[serde(default)]
    pub game_token: Option<String>,
    #[serde(default)]
    pub auth_provider: Option<String>,
    #[serde(default)]
    pub platform: Option<String>,
    #[serde(default)]
    pub flavor: Option<String>,
    #[serde(default)]
    pub upload_eligible: Option<bool>,
    #[serde(default)]
    pub game_path: Option<String>,
    #[serde(default)]
    pub locale: Option<String>,
}

#[derive(Debug, Serialize, Deserialize)]
pub struct SessionSyncResponse {
    pub accepted: bool,
    pub ui_state: i32,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub tap: Option<TapRecord>,
}

#[derive(Debug, Serialize, Deserialize)]
pub struct ToggleRequest {
    pub enable: bool,
    #[serde(default)]
    pub replace: bool,
    #[serde(default)]
    pub account_id: Option<String>,
}

#[derive(Debug, Serialize, Deserialize)]
pub struct ToggleResponse {
    pub accepted: bool,
    pub ui_state: i32,
}

#[derive(Debug, Serialize, Deserialize)]
pub struct AckTapRequest {
    pub tap_id: String,
}

#[derive(Debug, Serialize, Deserialize)]
pub struct AckTapResponse {
    pub acked: bool,
}

#[derive(Debug, Serialize, Deserialize)]
pub struct PeekTapResponse {
    #[serde(skip_serializing_if = "Option::is_none")]
    pub tap: Option<TapRecord>,
}

pub fn router(coordinator: Arc<GhostPushCoordinator>, expected_token: String) -> Router {
    let state = BridgeState {
        coordinator,
        expected_token: Arc::new(expected_token),
    };
    Router::new()
        .route("/v1/ghost-push/session", post(handle_session_sync))
        .route("/v1/ghost-push/toggle", post(handle_toggle))
        .route("/v1/ghost-push/ack-tap", post(handle_ack_tap))
        .route("/v1/ghost-push/peek-tap", post(handle_peek_tap))
        .route_layer(middleware::from_fn_with_state(
            state.clone(),
            guard_loopback,
        ))
        .with_state(state)
}

async fn guard_loopback(
    State(state): State<BridgeState>,
    headers: HeaderMap,
    request: Request,
    next: Next,
) -> Response {
    // Reject any browser-originated request immediately (`Origin` or any `Sec-Fetch-*` header)
    // so websites cannot probe or CSRF the loopback port.
    let has_browser_header = headers.contains_key(header::ORIGIN)
        || headers
            .keys()
            .any(|name| name.as_str().starts_with("sec-fetch-"));
    if has_browser_header {
        return StatusCode::FORBIDDEN.into_response();
    }
    let Some(raw_auth) = headers
        .get(header::AUTHORIZATION)
        .and_then(|value| value.to_str().ok())
    else {
        return StatusCode::UNAUTHORIZED.into_response();
    };
    let Some(token) = raw_auth.strip_prefix("Bearer ").map(str::trim) else {
        return StatusCode::UNAUTHORIZED.into_response();
    };
    if !constant_time_eq(token.as_bytes(), state.expected_token.as_bytes()) {
        return StatusCode::UNAUTHORIZED.into_response();
    }
    next.run(request).await
}

fn constant_time_eq(lhs: &[u8], rhs: &[u8]) -> bool {
    if lhs.len() != rhs.len() {
        return false;
    }
    let mut diff = 0u8;
    for (&a, &b) in lhs.iter().zip(rhs.iter()) {
        diff |= std::hint::black_box(a ^ b);
    }
    std::hint::black_box(diff) == 0
}

async fn handle_session_sync(
    State(state): State<BridgeState>,
    Json(payload): Json<SessionSyncRequest>,
) -> impl IntoResponse {
    let kind = match payload.kind.as_str() {
        "signed_in" => SessionKind::SignedIn,
        "signed_out" => SessionKind::SignedOut,
        _ => SessionKind::Unavailable,
    };
    let snapshot = DesktopSessionSnapshot {
        kind,
        account_id: payload.account_id,
        game_token: payload.game_token,
        auth_provider: payload.auth_provider.unwrap_or_else(|| "sdk".to_owned()),
        platform: payload.platform,
        flavor: payload.flavor,
        upload_eligible: payload.upload_eligible.unwrap_or(false),
        game_path: payload.game_path,
        locale: payload.locale,
    };
    let coordinator = state.coordinator;
    let Ok((accepted, ui_state, tap)) =
        tokio::task::spawn_blocking(move || coordinator.sync_session(snapshot)).await
    else {
        return StatusCode::INTERNAL_SERVER_ERROR.into_response();
    };
    (
        StatusCode::OK,
        Json(SessionSyncResponse {
            accepted,
            ui_state,
            tap,
        }),
    )
        .into_response()
}

async fn handle_toggle(
    State(state): State<BridgeState>,
    Json(payload): Json<ToggleRequest>,
) -> impl IntoResponse {
    let coordinator = state.coordinator;
    let Ok((accepted, ui_state)) = tokio::task::spawn_blocking(move || {
        coordinator.set_enabled(
            payload.enable,
            payload.replace,
            payload.account_id.as_deref(),
        )
    })
    .await
    else {
        return StatusCode::INTERNAL_SERVER_ERROR.into_response();
    };
    (StatusCode::OK, Json(ToggleResponse { accepted, ui_state })).into_response()
}

async fn handle_ack_tap(
    State(state): State<BridgeState>,
    Json(payload): Json<AckTapRequest>,
) -> impl IntoResponse {
    let coordinator = state.coordinator;
    let Ok(acked) = tokio::task::spawn_blocking(move || coordinator.ack_tap(&payload.tap_id)).await
    else {
        return StatusCode::INTERNAL_SERVER_ERROR.into_response();
    };
    (StatusCode::OK, Json(AckTapResponse { acked })).into_response()
}

async fn handle_peek_tap(State(state): State<BridgeState>) -> impl IntoResponse {
    let coordinator = state.coordinator;
    let Ok(tap) = tokio::task::spawn_blocking(move || coordinator.peek_tap()).await else {
        return StatusCode::INTERNAL_SERVER_ERROR.into_response();
    };
    (StatusCode::OK, Json(PeekTapResponse { tap })).into_response()
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::ghost_push::{
        coordinator::{UI_STATE_ENABLING, UI_STATE_SIGN_IN_REQUIRED},
        engine::{
            BoxFuture, PollInboxOutcome, PollTransport, RegisterPollGrantInput,
            RegisterPollGrantOutcome, RevokePollGrantOutcome,
        },
        launcher::GameFocusLauncher,
        notifier::{
            GhostNotificationClick, GhostNotificationPayload, GhostNotifier, GhostPermissionState,
        },
        store::{AesGcmCipher, GhostPushStore},
    };
    use axum::body::Body;
    use std::path::Path;
    use tokio::sync::watch;
    use tower::ServiceExt as _;

    struct NoopTransport;
    impl PollTransport for NoopTransport {
        fn register<'a>(
            &'a self,
            _input: RegisterPollGrantInput,
            _seq: u64,
            _rx: watch::Receiver<u64>,
        ) -> BoxFuture<'a, RegisterPollGrantOutcome> {
            Box::pin(async { RegisterPollGrantOutcome::Cancelled })
        }
        fn revoke<'a>(
            &'a self,
            _id: &'a str,
            _sec: &'a str,
            _gen: Option<&'a str>,
        ) -> BoxFuture<'a, RevokePollGrantOutcome> {
            Box::pin(async { RevokePollGrantOutcome::Revoked })
        }
        fn poll<'a>(&'a self, _tok: &'a str, _cur: &'a str) -> BoxFuture<'a, PollInboxOutcome> {
            Box::pin(async { PollInboxOutcome::Unauthorized })
        }
    }

    struct AlwaysAuthorizedNotifier;
    impl GhostNotifier for AlwaysAuthorizedNotifier {
        fn permission_state(&self) -> GhostPermissionState {
            GhostPermissionState::Authorized
        }
        fn request_permission(&self) -> GhostPermissionState {
            GhostPermissionState::Authorized
        }
        fn post_notification(
            &self,
            _p: &GhostNotificationPayload,
            _cb: Arc<dyn Fn(GhostNotificationClick) + Send + Sync>,
        ) -> anyhow::Result<()> {
            Ok(())
        }
    }

    struct NoopLauncher;
    impl GameFocusLauncher for NoopLauncher {
        fn focus_or_launch(&self, _game_path: &Path) -> anyhow::Result<()> {
            Ok(())
        }
    }

    #[tokio::test]
    async fn bridge_rejects_browser_origins_all_sec_fetch_headers_and_bad_tokens_and_serves_valid_bearer(
    ) {
        let dir = tempfile::tempdir().unwrap();
        let store = Arc::new(GhostPushStore::new(
            dir.path().to_path_buf(),
            Box::new(AesGcmCipher::new_random().unwrap()),
        ));
        let coord = GhostPushCoordinator::new(
            store,
            Arc::new(NoopTransport),
            Arc::new(AlwaysAuthorizedNotifier),
            Arc::new(NoopLauncher),
            Arc::new(|_| true),
            Arc::new(|| 1_800_000_000_000),
        )
        .unwrap();
        let token = "secret-bridge-token-0123456789abcdef0123456".to_owned();
        let app = router(coord, token.clone());

        // 1. Browser Origin and ANY Sec-Fetch-* header MUST fail closed with 403 even with Bearer token!
        for (hdr_name, hdr_val) in [
            ("Origin", "https://evil.example"),
            ("Sec-Fetch-Site", "cross-site"),
            ("Sec-Fetch-Mode", "cors"),
            ("Sec-Fetch-Dest", "empty"),
            ("Sec-Fetch-User", "?1"),
            ("Sec-Fetch-Storage-Access", "none"),
        ] {
            let csrf_req = Request::builder()
                .method("POST")
                .uri("/v1/ghost-push/session")
                .header(hdr_name, hdr_val)
                .header("Authorization", format!("Bearer {token}"))
                .header("Content-Type", "application/json")
                .body(Body::from(r#"{"kind":"unavailable"}"#))
                .unwrap();
            let csrf_res = app.clone().oneshot(csrf_req).await.unwrap();
            assert_eq!(
                csrf_res.status(),
                StatusCode::FORBIDDEN,
                "header {hdr_name} must be rejected"
            );
        }

        // 2. Wrong token -> 401.
        let unauth_req = Request::builder()
            .method("POST")
            .uri("/v1/ghost-push/session")
            .header("Authorization", "Bearer wrong-token")
            .header("Content-Type", "application/json")
            .body(Body::from(r#"{"kind":"unavailable"}"#))
            .unwrap();
        let unauth_res = app.clone().oneshot(unauth_req).await.unwrap();
        assert_eq!(unauth_res.status(), StatusCode::UNAUTHORIZED);

        // 3. Valid token with unavailable session -> 200 SignInRequired.
        let ok_req = Request::builder()
            .method("POST")
            .uri("/v1/ghost-push/session")
            .header("Authorization", format!("Bearer {token}"))
            .header("Content-Type", "application/json")
            .body(Body::from(r#"{"kind":"unavailable"}"#))
            .unwrap();
        let ok_res = app.clone().oneshot(ok_req).await.unwrap();
        assert_eq!(ok_res.status(), StatusCode::OK);
        let body_bytes = axum::body::to_bytes(ok_res.into_body(), 4096)
            .await
            .unwrap();
        let parsed: SessionSyncResponse = serde_json::from_slice(&body_bytes).unwrap();
        assert!(parsed.accepted);
        assert_eq!(parsed.ui_state, UI_STATE_SIGN_IN_REQUIRED);

        // 4. Valid signed_in + upload_eligible=true -> auto-queues Enabling!
        let signin_req = Request::builder()
            .method("POST")
            .uri("/v1/ghost-push/session")
            .header("Authorization", format!("Bearer {token}"))
            .header("Content-Type", "application/json")
            .body(Body::from(
                r#"{"kind":"signed_in","account_id":"9009","game_token":"tok","upload_eligible":true}"#,
            ))
            .unwrap();
        let signin_res = app.clone().oneshot(signin_req).await.unwrap();
        let bytes2 = axum::body::to_bytes(signin_res.into_body(), 4096)
            .await
            .unwrap();
        let parsed2: SessionSyncResponse = serde_json::from_slice(&bytes2).unwrap();
        assert_eq!(parsed2.ui_state, UI_STATE_ENABLING);

        // 5. Account-bound toggle for a mismatched account is rejected cleanly without mutating 9009!
        let wrong_acct_toggle = Request::builder()
            .method("POST")
            .uri("/v1/ghost-push/toggle")
            .header("Authorization", format!("Bearer {token}"))
            .header("Content-Type", "application/json")
            .body(Body::from(
                r#"{"enable":true,"replace":true,"account_id":"other-account"}"#,
            ))
            .unwrap();
        let toggle_res = app.oneshot(wrong_acct_toggle).await.unwrap();
        let toggle_bytes = axum::body::to_bytes(toggle_res.into_body(), 4096)
            .await
            .unwrap();
        let parsed_toggle: ToggleResponse = serde_json::from_slice(&toggle_bytes).unwrap();
        assert!(!parsed_toggle.accepted);
    }
}
