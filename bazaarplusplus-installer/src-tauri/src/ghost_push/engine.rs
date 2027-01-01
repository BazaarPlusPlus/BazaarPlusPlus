use serde::{Deserialize, Serialize};
use std::{future::Future, pin::Pin, time::Duration};
use tokio::sync::watch;

pub const DEFAULT_MOD_API_BASE_URL: &str = "https://mod-api-v6.bazaarplusplus.com";
const REQUEST_TIMEOUT: Duration = Duration::from_secs(12);

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct GameAccountClaimInput {
    pub account_id: String,
    pub game_token: String,
    pub auth_provider: String,
    pub platform: Option<String>,
    pub flavor: Option<String>,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct RegisterPollGrantInput {
    pub claim: GameAccountClaimInput,
    pub installation_id: String,
    pub revoke_hash: String,
    pub replace: bool,
    pub expected_generation: Option<String>,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct RegisterPollGrantSuccess {
    pub poll_token: String,
    pub generation: String,
    pub registration_version: i64,
    pub expires_at_ms: i64,
    pub poll_interval_seconds: u64,
    pub initial_cursor: String,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub enum RegisterPollGrantOutcome {
    Registered(RegisterPollGrantSuccess),
    Conflict { reason: Option<String> },
    RejectedToken,
    Cancelled,
    TransientError(String),
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub enum RevokePollGrantOutcome {
    Revoked,
    TransientError(String),
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct PollInboxItem {
    pub id: String,
    pub seq: i64,
    pub created_at_ms: i64,
    pub expires_at_ms: i64,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct PollInboxSuccess {
    pub latest: Option<PollInboxItem>,
    pub next_cursor: String,
    pub has_more: bool,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub enum PollInboxOutcome {
    Ok(PollInboxSuccess),
    Unauthorized,
    TransientError(String),
}

pub type BoxFuture<'a, T> = Pin<Box<dyn Future<Output = T> + Send + 'a>>;

pub trait PollTransport: Send + Sync {
    fn register<'a>(
        &'a self,
        input: RegisterPollGrantInput,
        expected_cancel_seq: u64,
        cancel_rx: watch::Receiver<u64>,
    ) -> BoxFuture<'a, RegisterPollGrantOutcome>;

    fn revoke<'a>(
        &'a self,
        installation_id: &'a str,
        revoke_secret: &'a str,
        generation: Option<&'a str>,
    ) -> BoxFuture<'a, RevokePollGrantOutcome>;

    fn poll<'a>(&'a self, poll_token: &'a str, cursor: &'a str) -> BoxFuture<'a, PollInboxOutcome>;
}

pub struct ReqwestPollTransport {
    base_url: String,
    client: reqwest::Client,
}

impl ReqwestPollTransport {
    pub fn new(base_url: impl Into<String>) -> anyhow::Result<Self> {
        let _ = rustls::crypto::ring::default_provider().install_default();
        let client = reqwest::Client::builder()
            .timeout(REQUEST_TIMEOUT)
            .build()?;
        Ok(Self {
            base_url: base_url.into().trim_end_matches('/').to_owned(),
            client,
        })
    }
}

#[derive(Deserialize)]
struct ErrorEnvelope {
    error: Option<ErrorBody>,
}

#[derive(Deserialize)]
struct ErrorBody {
    code: Option<String>,
    details: Option<ErrorDetails>,
}

#[derive(Deserialize)]
struct ErrorDetails {
    reason: Option<String>,
}

impl PollTransport for ReqwestPollTransport {
    fn register<'a>(
        &'a self,
        input: RegisterPollGrantInput,
        expected_cancel_seq: u64,
        mut cancel_rx: watch::Receiver<u64>,
    ) -> BoxFuture<'a, RegisterPollGrantOutcome> {
        Box::pin(async move {
            if *cancel_rx.borrow_and_update() != expected_cancel_seq {
                return RegisterPollGrantOutcome::Cancelled;
            }
            let mut body = serde_json::Map::new();
            body.insert(
                "game_account_id".to_owned(),
                serde_json::Value::String(input.claim.account_id),
            );
            body.insert(
                "game_token".to_owned(),
                serde_json::Value::String(input.claim.game_token),
            );
            if input.claim.auth_provider == "legacy" {
                body.insert(
                    "auth_provider".to_owned(),
                    serde_json::Value::String("legacy".to_owned()),
                );
                if let Some(platform) = input.claim.platform {
                    body.insert("platform".to_owned(), serde_json::Value::String(platform));
                }
                if let Some(flavor) = input.claim.flavor {
                    body.insert("flavor".to_owned(), serde_json::Value::String(flavor));
                }
            } else {
                body.insert(
                    "auth_provider".to_owned(),
                    serde_json::Value::String("sdk".to_owned()),
                );
            }
            body.insert(
                "installation_id".to_owned(),
                serde_json::Value::String(input.installation_id),
            );
            body.insert(
                "revoke_hash".to_owned(),
                serde_json::Value::String(input.revoke_hash),
            );
            body.insert(
                "slot".to_owned(),
                serde_json::Value::String("desktop".to_owned()),
            );
            if input.replace {
                body.insert("replace".to_owned(), serde_json::Value::Bool(true));
            }
            if let Some(expected_gen) = input.expected_generation {
                body.insert(
                    "expected_generation".to_owned(),
                    serde_json::Value::String(expected_gen),
                );
            }

            let url = format!("{}/push/poll/register", self.base_url);
            let request_fut = self.client.post(url).json(&body).send();
            let response = tokio::select! {
                biased;
                _ = cancel_rx.changed() => {
                    return RegisterPollGrantOutcome::Cancelled;
                }
                res = request_fut => match res {
                    Ok(resp) => resp,
                    Err(err) => return RegisterPollGrantOutcome::TransientError(err.to_string()),
                }
            };

            if *cancel_rx.borrow() != expected_cancel_seq {
                return RegisterPollGrantOutcome::Cancelled;
            }

            let status = response.status();
            let bytes = match response.bytes().await {
                Ok(bytes) => bytes,
                Err(err) => return RegisterPollGrantOutcome::TransientError(err.to_string()),
            };
            if *cancel_rx.borrow() != expected_cancel_seq {
                return RegisterPollGrantOutcome::Cancelled;
            }

            if status.as_u16() == 200 {
                match serde_json::from_slice::<RegisterPollGrantSuccess>(&bytes) {
                    Ok(parsed) if is_valid_register_response(&parsed) => {
                        RegisterPollGrantOutcome::Registered(parsed)
                    }
                    Ok(_) => RegisterPollGrantOutcome::TransientError(
                        "Invalid poll registration payload".to_owned(),
                    ),
                    Err(err) => RegisterPollGrantOutcome::TransientError(err.to_string()),
                }
            } else if status.as_u16() == 409 {
                let reason = serde_json::from_slice::<ErrorEnvelope>(&bytes)
                    .ok()
                    .and_then(|env| env.error)
                    .and_then(|err| err.details)
                    .and_then(|details| details.reason);
                RegisterPollGrantOutcome::Conflict { reason }
            } else if status.as_u16() == 401 || status.as_u16() == 403 {
                let code = serde_json::from_slice::<ErrorEnvelope>(&bytes)
                    .ok()
                    .and_then(|env| env.error)
                    .and_then(|err| err.code);
                if code.as_deref() == Some("game_token_rejected") || status.as_u16() == 401 {
                    RegisterPollGrantOutcome::RejectedToken
                } else {
                    RegisterPollGrantOutcome::TransientError(format!("HTTP {}", status.as_u16()))
                }
            } else {
                RegisterPollGrantOutcome::TransientError(format!("HTTP {}", status.as_u16()))
            }
        })
    }

    fn revoke<'a>(
        &'a self,
        installation_id: &'a str,
        revoke_secret: &'a str,
        generation: Option<&'a str>,
    ) -> BoxFuture<'a, RevokePollGrantOutcome> {
        Box::pin(async move {
            let mut body = serde_json::Map::new();
            body.insert(
                "installation_id".to_owned(),
                serde_json::Value::String(installation_id.to_owned()),
            );
            body.insert(
                "revoke_secret".to_owned(),
                serde_json::Value::String(revoke_secret.to_owned()),
            );
            if let Some(gen) = generation {
                if !gen.is_empty() {
                    body.insert(
                        "generation".to_owned(),
                        serde_json::Value::String(gen.to_owned()),
                    );
                }
            }
            let url = format!("{}/push/poll/register", self.base_url);
            match self.client.delete(url).json(&body).send().await {
                Ok(resp) if resp.status().as_u16() == 200 || resp.status().as_u16() == 204 => {
                    RevokePollGrantOutcome::Revoked
                }
                Ok(resp) => RevokePollGrantOutcome::TransientError(format!(
                    "HTTP {}",
                    resp.status().as_u16()
                )),
                Err(err) => RevokePollGrantOutcome::TransientError(err.to_string()),
            }
        })
    }

    fn poll<'a>(&'a self, poll_token: &'a str, cursor: &'a str) -> BoxFuture<'a, PollInboxOutcome> {
        Box::pin(async move {
            let url = match reqwest::Url::parse_with_params(
                &format!("{}/ghost-battles/inbox/poll", self.base_url),
                &[("after", cursor)],
            ) {
                Ok(url) => url,
                Err(err) => return PollInboxOutcome::TransientError(err.to_string()),
            };
            let response = match self.client.get(url).bearer_auth(poll_token).send().await {
                Ok(resp) => resp,
                Err(err) => return PollInboxOutcome::TransientError(err.to_string()),
            };
            let status = response.status();
            if status.as_u16() == 401 {
                return PollInboxOutcome::Unauthorized;
            }
            if status.as_u16() != 200 {
                return PollInboxOutcome::TransientError(format!("HTTP {}", status.as_u16()));
            }
            match response.json::<PollInboxSuccess>().await {
                Ok(body) if is_valid_poll_response(&body) => PollInboxOutcome::Ok(body),
                Ok(_) => PollInboxOutcome::TransientError("Invalid poll inbox payload".to_owned()),
                Err(err) => PollInboxOutcome::TransientError(err.to_string()),
            }
        })
    }
}

pub fn is_valid_locator(value: &str) -> bool {
    value.len() == 22
        && value
            .bytes()
            .all(|b| b.is_ascii_alphanumeric() || b == b'-' || b == b'_')
}

fn is_valid_register_response(resp: &RegisterPollGrantSuccess) -> bool {
    resp.poll_token.starts_with("bppp1.")
        && resp.poll_token.len() == 49
        && is_valid_locator(&resp.generation)
        && resp.registration_version >= 1
        && resp.expires_at_ms > 0
        && !resp.initial_cursor.is_empty()
}

fn is_valid_poll_response(resp: &PollInboxSuccess) -> bool {
    if resp.next_cursor.is_empty() || resp.next_cursor.len() > 128 {
        return false;
    }
    if let Some(item) = &resp.latest {
        if !is_valid_locator(&item.id) || item.seq <= 0 || item.expires_at_ms <= 0 {
            return false;
        }
    }
    true
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::{
        sync::{
            atomic::{AtomicUsize, Ordering},
            Arc,
        },
        time::Instant,
    };
    use tokio::{
        io::{AsyncReadExt as _, AsyncWriteExt as _},
        net::TcpListener,
    };

    fn sample_input() -> RegisterPollGrantInput {
        RegisterPollGrantInput {
            claim: GameAccountClaimInput {
                account_id: "9001".to_owned(),
                game_token: "live-tok".to_owned(),
                auth_provider: "sdk".to_owned(),
                platform: None,
                flavor: None,
            },
            installation_id: format!("d{}", "a".repeat(32)),
            revoke_hash: "b".repeat(64),
            replace: true,
            expected_generation: None,
        }
    }

    #[tokio::test]
    async fn reqwest_transport_sends_desktop_slot_and_zero_post_when_cancelled() {
        let listener = TcpListener::bind(("127.0.0.1", 0)).await.unwrap();
        let addr = listener.local_addr().unwrap();
        let transport = ReqwestPollTransport::new(format!("http://{addr}")).unwrap();

        // 1. Pre-cancelled watch channel sends 0 TCP connections / 0 POST bytes.
        let accepted = Arc::new(AtomicUsize::new(0));
        let accepted_bg = Arc::clone(&accepted);
        let pre_listener = TcpListener::bind(("127.0.0.1", 0)).await.unwrap();
        let pre_addr = pre_listener.local_addr().unwrap();
        let pre_server = tokio::spawn(async move {
            if tokio::time::timeout(Duration::from_millis(120), pre_listener.accept())
                .await
                .is_ok()
            {
                accepted_bg.fetch_add(1, Ordering::SeqCst);
            }
        });
        let (tx, rx) = watch::channel(1u64);
        let pre_transport = ReqwestPollTransport::new(format!("http://{pre_addr}")).unwrap();
        let pre_out = pre_transport.register(sample_input(), 0, rx).await;
        assert_eq!(pre_out, RegisterPollGrantOutcome::Cancelled);
        pre_server.await.unwrap();
        assert_eq!(accepted.load(Ordering::SeqCst), 0);
        drop(tx);

        // 2. Mid-flight cancellation while server stalls aborts immediately without waiting 12s.
        let (tx2, rx2) = watch::channel(5u64);
        let (connected_tx, connected_rx) = tokio::sync::oneshot::channel();
        let hold_server = tokio::spawn(async move {
            let (_sock, _) = listener.accept().await.unwrap();
            let _ = connected_tx.send(());
            tokio::time::sleep(Duration::from_secs(5)).await;
        });
        let started = Instant::now();
        let cancel_driver = tokio::spawn(async move {
            let _ = connected_rx.await;
            let _ = tx2.send_replace(6);
        });
        let mid_out = transport.register(sample_input(), 5, rx2).await;
        assert_eq!(mid_out, RegisterPollGrantOutcome::Cancelled);
        assert!(started.elapsed() < Duration::from_secs(2));
        cancel_driver.await.unwrap();
        hold_server.abort();

        // 3. Normal 200 response verifies `slot: "desktop"` in wire JSON body.
        let ok_listener = TcpListener::bind(("127.0.0.1", 0)).await.unwrap();
        let ok_addr = ok_listener.local_addr().unwrap();
        let ok_server = tokio::spawn(async move {
            let (mut sock, _) = ok_listener.accept().await.unwrap();
            let mut buf = vec![0u8; 4096];
            let n = sock.read(&mut buf).await.unwrap();
            let req_text = String::from_utf8_lossy(&buf[..n]).into_owned();
            let body = format!(
                r#"{{"poll_token":"bppp1.{}","generation":"{}","registration_version":1,"expires_at_ms":1900000000000,"poll_interval_seconds":900,"initial_cursor":"p1.0.ok"}}"#,
                "P".repeat(43),
                "G".repeat(22)
            );
            let resp = format!(
                "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {}\r\nConnection: close\r\n\r\n{}",
                body.len(),
                body
            );
            sock.write_all(resp.as_bytes()).await.unwrap();
            req_text
        });
        let (_tx3, rx3) = watch::channel(9u64);
        let ok_transport = ReqwestPollTransport::new(format!("http://{ok_addr}")).unwrap();
        let ok_out = ok_transport.register(sample_input(), 9, rx3).await;
        let wire_req = ok_server.await.unwrap();
        assert!(matches!(ok_out, RegisterPollGrantOutcome::Registered(_)));
        assert!(wire_req.contains(r#""slot":"desktop""#));
        assert!(wire_req.contains(r#""replace":true"#));
    }
}
