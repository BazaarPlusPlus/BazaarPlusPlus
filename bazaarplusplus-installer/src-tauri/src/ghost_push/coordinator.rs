use super::{
    engine::{
        is_valid_locator, GameAccountClaimInput, PollInboxOutcome, PollTransport,
        RegisterPollGrantInput, RegisterPollGrantOutcome, RevokePollGrantOutcome,
    },
    launcher::GameFocusLauncher,
    notifier::{
        GhostNotificationClick, GhostNotificationPayload, GhostNotifier, GhostPermissionState,
    },
    store::{
        generate_opaque_tap_id, generate_secret_token, sha256_hex, GhostPushStore, PendingRevoke,
        StoredGhostPushState, StoredGrantStatus, TapRecord,
    },
};
use std::{
    path::{Path, PathBuf},
    sync::{Arc, Mutex},
};
use time::{format_description::well_known::Iso8601, OffsetDateTime};
use tokio::sync::{watch, Mutex as AsyncMutex, Notify};

pub const UI_STATE_SIGN_IN_REQUIRED: i32 = 1;
pub const UI_STATE_ENABLING: i32 = 2;
pub const UI_STATE_DISABLING: i32 = 3;
pub const UI_STATE_CONFLICT_OTHER_DEVICE: i32 = 4;
pub const UI_STATE_PERMISSION_DENIED: i32 = 5;
pub const UI_STATE_ENABLED: i32 = 6;
pub const UI_STATE_DISABLED: i32 = 7;

const RENEWAL_THRESHOLD_MS: i64 = 23 * 24 * 60 * 60 * 1000;
const AUTO_RETRY_BACKOFF_MS: i64 = 60 * 1000;
const TAP_TTL_MS: i64 = 15 * 60 * 1000;
const DAILY_NOTIFICATION_QUOTA: u32 = 3;
const MAX_DRAIN_PAGES_PER_TICK: usize = 3;
const MAX_RECONCILE_STEPS: usize = 4;
const DEFAULT_POLL_INTERVAL_SECONDS: u64 = 900;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum SessionKind {
    Unavailable,
    SignedOut,
    SignedIn,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct DesktopSessionSnapshot {
    pub kind: SessionKind,
    pub account_id: Option<String>,
    pub game_token: Option<String>,
    pub auth_provider: String,
    pub platform: Option<String>,
    pub flavor: Option<String>,
    pub upload_eligible: bool,
    pub game_path: Option<String>,
    pub locale: Option<String>,
}

#[derive(Clone, Debug, PartialEq, Eq)]
enum InFlightOp {
    None,
    Registering { account_id: String },
    Revoking,
}

#[derive(Clone, Debug)]
struct DesiredRegister {
    account_id: String,
    replace: bool,
    expected_generation: Option<String>,
    expected_seq: u64,
}

#[derive(Clone, Debug, PartialEq, Eq)]
enum ObservedAccountAuthority {
    Unknown,
    SignedOut,
    Account(String),
}

struct CoordinatorInner {
    installation_id: String,
    state: StoredGhostPushState,
    state_unreadable: bool,
    disable_marker_unreadable: bool,
    active_tap: Option<TapRecord>,
    live_session: Option<DesktopSessionSnapshot>,
    observed_authority: ObservedAccountAuthority,
    permission_denied_account: Option<String>,
    auto_backoff_until_ms: i64,
    auto_backoff_account: Option<String>,
    desired_register: Option<DesiredRegister>,
    in_flight: InFlightOp,
    disable_signal_seq: u64,
    state_save_pending: bool,
}

impl CoordinatorInner {
    fn authorizes_poll(&self, account: &str, generation: &str, expected_seq: u64) -> bool {
        !self.state_unreadable
            && !self.disable_marker_unreadable
            && self.disable_signal_seq == expected_seq
            && self.state.status == StoredGrantStatus::Active
            && self.state.account_id.as_deref() == Some(account)
            && self.state.generation.as_deref() == Some(generation)
            && !self.state.is_opted_out(account)
            && !self.conflicts_with_observed_authority(account)
    }

    fn conflicts_with_observed_authority(&self, grant_account: &str) -> bool {
        match &self.observed_authority {
            ObservedAccountAuthority::Unknown => false,
            ObservedAccountAuthority::SignedOut => true,
            ObservedAccountAuthority::Account(confirmed) => confirmed != grant_account,
        }
    }
}

pub struct GhostPushCoordinator {
    store: Arc<GhostPushStore>,
    transport: Arc<dyn PollTransport>,
    notifier: Arc<dyn GhostNotifier>,
    launcher: Arc<dyn GameFocusLauncher>,
    game_path_validator: Arc<dyn Fn(&Path) -> bool + Send + Sync>,
    clock_ms: Arc<dyn Fn() -> i64 + Send + Sync>,
    /// Single synchronous state lock. Lock order is strictly:
    /// `network_gate` (async) -> `inner` (sync) -> `store.file_lock` (sync).
    inner: Mutex<CoordinatorInner>,
    network_gate: AsyncMutex<()>,
    cancel_tx: watch::Sender<u64>,
    work_notify: Notify,
}

impl GhostPushCoordinator {
    pub fn new(
        store: Arc<GhostPushStore>,
        transport: Arc<dyn PollTransport>,
        notifier: Arc<dyn GhostNotifier>,
        launcher: Arc<dyn GameFocusLauncher>,
        game_path_validator: Arc<dyn Fn(&Path) -> bool + Send + Sync>,
        clock_ms: Arc<dyn Fn() -> i64 + Send + Sync>,
    ) -> anyhow::Result<Arc<Self>> {
        let installation_id = store.get_or_create_installation_id()?;
        let (mut state, state_unreadable) = match store.load_state() {
            Ok(loaded) => (loaded, false),
            Err(err) => {
                eprintln!(
                    "ghost push credentials currently unreadable; pausing auto-register without overwriting: {err}"
                );
                (StoredGhostPushState::default(), true)
            }
        };
        let active_tap = store.load_tap().ok().flatten();
        let mut state_save_pending = false;

        if !state_unreadable {
            if let Some(staged) = state.staged_revoke.take() {
                state.enqueue_revoke(staged);
                state_save_pending = store.save_state(&state).is_err();
            }
        }

        let (cancel_tx, _) = watch::channel(0u64);
        let coordinator = Arc::new(Self {
            store,
            transport,
            notifier,
            launcher,
            game_path_validator,
            clock_ms,
            inner: Mutex::new(CoordinatorInner {
                installation_id,
                state,
                state_unreadable,
                disable_marker_unreadable: false,
                active_tap,
                live_session: None,
                observed_authority: ObservedAccountAuthority::Unknown,
                permission_denied_account: None,
                auto_backoff_until_ms: 0,
                auto_backoff_account: None,
                desired_register: None,
                in_flight: InFlightOp::None,
                disable_signal_seq: 0,
                state_save_pending,
            }),
            network_gate: AsyncMutex::new(()),
            cancel_tx,
            work_notify: Notify::new(),
        });

        let has_startup_revokes = {
            let mut guard = coordinator.inner.lock().expect("coordinator lock poisoned");
            coordinator.absorb_external_disable_locked(&mut guard);
            !guard.state_unreadable
                && !guard.disable_marker_unreadable
                && !guard.state.pending_revokes.is_empty()
        };
        if has_startup_revokes {
            coordinator.work_notify.notify_one();
        }
        Ok(coordinator)
    }

    pub fn now_ms(&self) -> i64 {
        (self.clock_ms)()
    }

    pub fn poll_interval_seconds(&self) -> u64 {
        let guard = self.inner.lock().expect("coordinator lock poisoned");
        let secs = guard.state.poll_interval_seconds;
        if secs >= 60 {
            secs
        } else {
            DEFAULT_POLL_INTERVAL_SECONDS
        }
    }

    pub fn work_notifier(&self) -> &Notify {
        &self.work_notify
    }

    #[cfg(test)]
    pub fn read_ui_state(&self, current_account_id: Option<&str>) -> i32 {
        let mut guard = self.inner.lock().expect("coordinator lock poisoned");
        self.absorb_external_disable_locked(&mut guard);
        self.compute_ui_state_locked(&guard, current_account_id)
    }

    fn ensure_state_readable_locked(&self, guard: &mut CoordinatorInner) -> bool {
        if !guard.state_unreadable {
            return true;
        }
        let Ok(mut recovered) = self.store.load_state() else {
            return false;
        };
        let mut dirty = false;
        if let Some(staged) = recovered.staged_revoke.take() {
            recovered.enqueue_revoke(staged);
            dirty = true;
        }
        for acct in &guard.state.opt_out_accounts {
            if !recovered.is_opted_out(acct) {
                recovered.set_opted_out(acct, true);
                dirty = true;
            }
        }
        for rev in &guard.state.pending_revokes {
            recovered.enqueue_revoke(rev.clone());
            dirty = true;
        }
        if recovered.game_path.is_none() && guard.state.game_path.is_some() {
            recovered.game_path = guard.state.game_path.clone();
            dirty = true;
        }
        if guard.state.locale.is_some() && guard.state.locale != recovered.locale {
            recovered.locale.clone_from(&guard.state.locale);
            dirty = true;
        }
        guard.state = recovered;
        guard.state_unreadable = false;
        if dirty {
            guard.state_save_pending = self.store.save_state(&guard.state).is_err();
        }
        true
    }

    /// Applies either a global sign-out (`target_account == None`) or an account-scoped opt-out
    /// (`target_account == Some(acct)`), shared identically by online `/toggle` and offline
    /// `disable-*.pending` files so a late disable for Account A never revokes Account B's active
    /// grant, clears B's tap, or drops B's queued `desired_register`.
    fn apply_disable_target_locked(
        &self,
        guard: &mut CoordinatorInner,
        target_account: Option<&str>,
    ) -> bool {
        let Some(acct) = target_account.map(str::trim).filter(|id| !id.is_empty()) else {
            guard.disable_signal_seq = guard.disable_signal_seq.wrapping_add(1);
            let _ = self.cancel_tx.send_replace(guard.disable_signal_seq);
            guard.desired_register = None;
            guard.active_tap = None;
            let tap_cleared = self.store.clear_tap().is_ok();
            if !guard.state_unreadable {
                let inst_id = guard.installation_id.clone();
                guard.state.flush_active_and_staged_to_revokes(&inst_id);
            }
            return tap_cleared;
        };

        guard.state.set_opted_out(acct, true);
        if guard.permission_denied_account.as_deref() == Some(acct) {
            guard.permission_denied_account = None;
        }
        if guard
            .desired_register
            .as_ref()
            .is_some_and(|d| d.account_id == acct)
        {
            guard.desired_register = None;
        }

        let mut tap_cleared = true;
        if guard
            .active_tap
            .as_ref()
            .is_some_and(|tap| tap.account_id == acct)
        {
            guard.active_tap = None;
            tap_cleared = self.store.clear_tap().is_ok();
        }

        let inflight_matches = matches!(
            &guard.in_flight,
            InFlightOp::Registering { account_id } if account_id == acct
        );
        let state_matches =
            !guard.state_unreadable && guard.state.account_id.as_deref() == Some(acct);

        if inflight_matches || state_matches {
            guard.disable_signal_seq = guard.disable_signal_seq.wrapping_add(1);
            let _ = self.cancel_tx.send_replace(guard.disable_signal_seq);
            if let Some(other_desired) = guard.desired_register.as_mut() {
                other_desired.expected_seq = guard.disable_signal_seq;
            }
            if inflight_matches && !guard.state_unreadable {
                if let Some(staged) = guard.state.staged_revoke.take() {
                    guard.state.enqueue_revoke(staged);
                }
            }
            if state_matches {
                let inst_id = guard.installation_id.clone();
                if let Some(secret) = guard.state.revoke_secret.take() {
                    let gen = guard.state.generation.take();
                    guard.state.enqueue_revoke(PendingRevoke {
                        installation_id: inst_id,
                        revoke_secret: secret,
                        generation: gen,
                    });
                }
                guard.state.status = StoredGrantStatus::None;
                guard.state.account_id = None;
                guard.state.poll_token = None;
                guard.state.generation = None;
                guard.state.registration_version = 0;
                guard.state.registered_at_ms = 0;
                guard.state.expires_at_ms = 0;
                guard.state.cursor = None;
            }
        }
        tap_cleared
    }

    fn absorb_external_disable_locked(&self, guard: &mut CoordinatorInner) {
        let was_unreadable = guard.state_unreadable;
        let readable = self.ensure_state_readable_locked(guard);
        let scan = self.store.read_pending_disables();

        if scan.has_unreadable {
            guard.disable_marker_unreadable = true;
            guard.disable_signal_seq = guard.disable_signal_seq.wrapping_add(1);
            let _ = self.cancel_tx.send_replace(guard.disable_signal_seq);
            guard.desired_register = None;
        } else {
            guard.disable_marker_unreadable = false;
        }

        if !scan.claimed.is_empty() {
            // An offline sign-out supersedes the retained SDK token. Internal grant cleanup
            // during an account switch must keep the new session.
            if scan
                .claimed
                .iter()
                .any(|marker| marker.opt_out_account_id.is_none())
            {
                guard.live_session = None;
                guard.observed_authority = ObservedAccountAuthority::SignedOut;
            }
            if !readable {
                for marker in &scan.claimed {
                    let _ = self
                        .apply_disable_target_locked(guard, marker.opt_out_account_id.as_deref());
                }
                return;
            }

            let mut all_taps_cleared = true;
            for marker in &scan.claimed {
                if !self.apply_disable_target_locked(guard, marker.opt_out_account_id.as_deref()) {
                    all_taps_cleared = false;
                }
            }
            let saved = self.store.save_state(&guard.state).is_ok();
            guard.state_save_pending = !saved;
            if saved && all_taps_cleared {
                let _ = self.store.remove_claimed_disables(&scan.claimed);
            }
            if !guard.state.pending_revokes.is_empty() {
                self.work_notify.notify_one();
            }
        }

        if was_unreadable && readable {
            let now = self.now_ms();
            let (_, wake) = self.reconcile_live_session_locked(guard, now);
            if wake {
                self.work_notify.notify_one();
            }
        }
    }

    /// Enforces consistency between `guard.live_session` / `guard.observed_authority` and
    /// `guard.state` on session changes, credential recovery and background worker ticks.
    fn reconcile_live_session_locked(
        &self,
        guard: &mut CoordinatorInner,
        now: i64,
    ) -> (bool, bool) {
        let mut wake = false;

        match guard.live_session.clone() {
            None
            | Some(DesktopSessionSnapshot {
                kind: SessionKind::Unavailable,
                ..
            }) => match guard.observed_authority.clone() {
                ObservedAccountAuthority::Unknown => {}
                ObservedAccountAuthority::SignedOut => {
                    guard.desired_register = None;
                    guard.permission_denied_account = None;
                    if guard.state_unreadable {
                        let _ = self.apply_disable_target_locked(guard, None);
                        if self.store.mark_pending_disable(None).is_err() {
                            return (false, false);
                        }
                        return (true, false);
                    }
                    let had_grant_or_in_flight = guard.state.account_id.is_some()
                        || guard.state.staged_revoke.is_some()
                        || matches!(guard.in_flight, InFlightOp::Registering { .. });
                    if had_grant_or_in_flight || guard.active_tap.is_some() {
                        if !self.persist_disable_target_locked(guard, None) {
                            return (false, !guard.state.pending_revokes.is_empty());
                        }
                        wake = true;
                    }
                }
                ObservedAccountAuthority::Account(confirmed_acct) => {
                    if guard
                        .active_tap
                        .as_ref()
                        .is_some_and(|tap| tap.account_id != confirmed_acct)
                    {
                        guard.active_tap = None;
                        let _ = self.store.clear_tap();
                    }
                    if !guard.state_unreadable {
                        let in_flight_other = matches!(
                            &guard.in_flight,
                            InFlightOp::Registering { account_id: inflight } if inflight != &confirmed_acct
                        );
                        let switched_account = guard
                            .state
                            .account_id
                            .as_deref()
                            .is_some_and(|prev| prev != confirmed_acct)
                            || guard
                                .desired_register
                                .as_ref()
                                .is_some_and(|d| d.account_id != confirmed_acct)
                            || in_flight_other;
                        if switched_account {
                            guard.desired_register = None;
                            guard.permission_denied_account = None;
                            if !self.persist_disable_target_locked(guard, None) {
                                return (false, !guard.state.pending_revokes.is_empty());
                            }
                            wake = true;
                        }
                        if guard.state_save_pending {
                            guard.state_save_pending = self.store.save_state(&guard.state).is_err();
                        }
                    }
                }
            },
            Some(DesktopSessionSnapshot {
                kind: SessionKind::SignedOut,
                ..
            }) => {
                guard.desired_register = None;
                guard.permission_denied_account = None;
                if guard.state_unreadable {
                    let _ = self.apply_disable_target_locked(guard, None);
                    if self.store.mark_pending_disable(None).is_err() {
                        return (false, false);
                    }
                    return (true, false);
                }
                let had_grant_or_in_flight = guard.state.account_id.is_some()
                    || guard.state.staged_revoke.is_some()
                    || matches!(guard.in_flight, InFlightOp::Registering { .. });
                if had_grant_or_in_flight || guard.active_tap.is_some() {
                    if !self.persist_disable_target_locked(guard, None) {
                        return (false, !guard.state.pending_revokes.is_empty());
                    }
                    wake = true;
                }
            }
            Some(snapshot) => {
                let account_id = snapshot
                    .account_id
                    .as_deref()
                    .map(str::trim)
                    .unwrap_or_default()
                    .to_owned();
                let token_ok = snapshot
                    .game_token
                    .as_deref()
                    .is_some_and(|t| !t.trim().is_empty());
                if account_id.is_empty() || !token_ok {
                    return (true, false);
                }

                if guard.state_unreadable {
                    if let Some(tap) = &guard.active_tap {
                        if tap.account_id != account_id {
                            guard.active_tap = None;
                            let _ = self.store.clear_tap();
                        }
                    }
                    return (true, false);
                }

                let in_flight_other_account = matches!(
                    &guard.in_flight,
                    InFlightOp::Registering { account_id: inflight } if inflight != &account_id
                );
                let switched_account = guard
                    .state
                    .account_id
                    .as_deref()
                    .is_some_and(|prev| prev != account_id)
                    || guard
                        .desired_register
                        .as_ref()
                        .is_some_and(|d| d.account_id != account_id)
                    || in_flight_other_account;

                if switched_account {
                    guard.desired_register = None;
                    guard.permission_denied_account = None;
                    if !self.persist_disable_target_locked(guard, None) {
                        return (false, false);
                    }
                    wake = true;
                }

                if let Some(tap) = &guard.active_tap {
                    if tap.account_id != account_id {
                        guard.active_tap = None;
                        let _ = self.store.clear_tap();
                    }
                }

                if guard.state_save_pending {
                    guard.state_save_pending = self.store.save_state(&guard.state).is_err();
                }

                if guard.disable_marker_unreadable || guard.state.is_opted_out(&account_id) {
                    return (true, wake);
                }

                let same_active = guard.state.account_id.as_deref() == Some(account_id.as_str())
                    && guard.state.status == StoredGrantStatus::Active
                    && guard.state.expires_at_ms > now;
                let already_registering_same = matches!(
                    &guard.in_flight,
                    InFlightOp::Registering { account_id: inflight } if inflight == &account_id
                );
                let backed_off = guard.auto_backoff_account.as_deref() == Some(account_id.as_str())
                    && now < guard.auto_backoff_until_ms;

                if same_active {
                    if guard.state.expires_at_ms - now <= RENEWAL_THRESHOLD_MS
                        && !backed_off
                        && guard.desired_register.is_none()
                        && !already_registering_same
                    {
                        guard.desired_register = Some(DesiredRegister {
                            account_id: account_id.clone(),
                            replace: false,
                            expected_generation: guard.state.generation.clone(),
                            expected_seq: guard.disable_signal_seq,
                        });
                        wake = true;
                    }
                } else if snapshot.upload_eligible
                    && !backed_off
                    && guard.desired_register.is_none()
                    && !already_registering_same
                {
                    let in_conflict = guard.state.account_id.as_deref()
                        == Some(account_id.as_str())
                        && guard.state.status == StoredGrantStatus::Conflict;
                    let perm_denied =
                        guard.permission_denied_account.as_deref() == Some(account_id.as_str());

                    if !in_conflict && !perm_denied {
                        guard.desired_register = Some(DesiredRegister {
                            account_id,
                            replace: false,
                            expected_generation: None,
                            expected_seq: guard.disable_signal_seq,
                        });
                        wake = true;
                    }
                }
            }
        }
        (true, wake)
    }

    fn compute_ui_state_locked(
        &self,
        guard: &CoordinatorInner,
        current_account_id: Option<&str>,
    ) -> i32 {
        let effective_account = current_account_id
            .filter(|id| !id.trim().is_empty())
            .or_else(|| {
                guard
                    .live_session
                    .as_ref()
                    .filter(|s| s.kind == SessionKind::SignedIn)
                    .and_then(|s| s.account_id.as_deref())
            });

        if guard.state_unreadable || guard.disable_marker_unreadable {
            return if effective_account.is_some() {
                UI_STATE_DISABLED
            } else {
                UI_STATE_SIGN_IN_REQUIRED
            };
        }

        if guard.in_flight == InFlightOp::Revoking && guard.desired_register.is_none() {
            return UI_STATE_DISABLING;
        }

        if let Some(account_id) = effective_account {
            if guard.state.account_id.as_deref() == Some(account_id)
                && guard.state.status == StoredGrantStatus::Active
                && guard.state.expires_at_ms > self.now_ms()
            {
                if self.notifier.permission_state() == GhostPermissionState::Denied {
                    return UI_STATE_PERMISSION_DENIED;
                }
                return UI_STATE_ENABLED;
            }
        }

        let registering_for_effective = match (&guard.in_flight, effective_account) {
            (InFlightOp::Registering { account_id }, Some(eff)) => account_id == eff,
            (InFlightOp::Registering { .. }, None) => true,
            _ => false,
        };
        let desired_for_effective = match (&guard.desired_register, effective_account) {
            (Some(d), Some(eff)) => d.account_id == eff,
            (Some(_), None) => true,
            _ => false,
        };
        if registering_for_effective || desired_for_effective {
            return UI_STATE_ENABLING;
        }

        let Some(account_id) = effective_account else {
            return UI_STATE_SIGN_IN_REQUIRED;
        };

        if guard.permission_denied_account.as_deref() == Some(account_id)
            && self.notifier.permission_state() == GhostPermissionState::Denied
        {
            return UI_STATE_PERMISSION_DENIED;
        }

        if guard.state.account_id.as_deref() == Some(account_id)
            && guard.state.status == StoredGrantStatus::Conflict
        {
            return UI_STATE_CONFLICT_OTHER_DEVICE;
        }
        UI_STATE_DISABLED
    }

    pub fn peek_tap(&self) -> Option<TapRecord> {
        let now = self.now_ms();
        let mut guard = self.inner.lock().expect("coordinator lock poisoned");
        self.absorb_external_disable_locked(&mut guard);
        self.peek_tap_locked(&mut guard, now)
    }

    pub fn ack_tap(&self, tap_id: &str) -> bool {
        if tap_id.trim().is_empty() {
            return false;
        }
        let mut guard = self.inner.lock().expect("coordinator lock poisoned");
        self.absorb_external_disable_locked(&mut guard);
        let matches = guard
            .active_tap
            .as_ref()
            .is_some_and(|tap| tap.tap_id == tap_id);
        if !matches {
            return true;
        }
        if self.store.clear_tap().is_ok() {
            guard.active_tap = None;
            true
        } else {
            false
        }
    }

    pub fn handle_notification_click(&self, click: GhostNotificationClick) {
        if !is_valid_locator(&click.locator) || click.account_id.trim().is_empty() {
            return;
        }
        let now = self.now_ms();
        if click.expires_at_ms > 0 && click.expires_at_ms <= now {
            return;
        }
        let game_path_to_launch = {
            let mut guard = self.inner.lock().expect("coordinator lock poisoned");
            self.absorb_external_disable_locked(&mut guard);
            if guard.state_unreadable
                || guard.disable_marker_unreadable
                || guard.conflicts_with_observed_authority(&click.account_id)
            {
                return;
            }
            if let Some(session) = &guard.live_session {
                if session.kind == SessionKind::SignedOut {
                    return;
                }
                if session.kind == SessionKind::SignedIn
                    && session.account_id.as_deref() != Some(click.account_id.as_str())
                {
                    return;
                }
            }
            if guard.state.account_id.as_deref() != Some(click.account_id.as_str())
                || guard.state.status != StoredGrantStatus::Active
            {
                return;
            }
            let Ok(tap_id) = generate_opaque_tap_id() else {
                return;
            };
            let record = TapRecord {
                tap_id,
                locator: click.locator,
                account_id: click.account_id,
                tapped_at_ms: now,
                expires_at_ms: click.expires_at_ms,
            };
            if self.store.save_tap(&record).is_err() {
                return;
            }
            guard.active_tap = Some(record);
            guard.state.game_path.clone()
        };

        if let Some(raw_path) = game_path_to_launch {
            let path = PathBuf::from(raw_path);
            if (self.game_path_validator)(&path) {
                let _ = self.launcher.focus_or_launch(&path);
            }
        }
    }

    pub fn sync_session(
        &self,
        mut snapshot: DesktopSessionSnapshot,
    ) -> (bool, i32, Option<TapRecord>) {
        let now = self.now_ms();
        let mut guard = self.inner.lock().expect("coordinator lock poisoned");
        let mut preferences_changed = false;
        if let Some(locale) = snapshot
            .locale
            .as_deref()
            .map(str::trim)
            .filter(|s| !s.is_empty())
        {
            if guard.state.locale.as_deref() != Some(locale) {
                guard.state.locale = Some(locale.to_owned());
                preferences_changed = true;
            }
        }
        if let Some(raw_path) = snapshot
            .game_path
            .as_deref()
            .map(str::trim)
            .filter(|s| !s.is_empty())
        {
            if (self.game_path_validator)(Path::new(raw_path))
                && guard.state.game_path.as_deref() != Some(raw_path)
            {
                guard.state.game_path = Some(raw_path.to_owned());
                preferences_changed = true;
            }
        }
        if preferences_changed && !guard.state_unreadable {
            guard.state_save_pending = self.store.save_state(&guard.state).is_err();
        }

        match snapshot.kind {
            SessionKind::SignedIn => {
                let trimmed_acct = snapshot
                    .account_id
                    .as_deref()
                    .map(str::trim)
                    .unwrap_or_default()
                    .to_owned();
                let tok_ok = snapshot
                    .game_token
                    .as_deref()
                    .is_some_and(|t| !t.trim().is_empty());
                if trimmed_acct.is_empty() || !tok_ok {
                    self.absorb_external_disable_locked(&mut guard);
                    let ui = self.compute_ui_state_locked(&guard, None);
                    return (true, ui, self.peek_tap_locked(&mut guard, now));
                }
                snapshot.account_id = Some(trimmed_acct.clone());
                guard.observed_authority = ObservedAccountAuthority::Account(trimmed_acct);
            }
            SessionKind::SignedOut => {
                guard.observed_authority = ObservedAccountAuthority::SignedOut;
            }
            SessionKind::Unavailable => {}
        }

        guard.live_session = Some(snapshot);
        self.absorb_external_disable_locked(&mut guard);
        let (ok, wake) = self.reconcile_live_session_locked(&mut guard, now);
        if wake {
            self.work_notify.notify_one();
        }
        if !ok {
            return (false, UI_STATE_DISABLING, None);
        }
        let current_acct = guard
            .live_session
            .as_ref()
            .filter(|s| s.kind == SessionKind::SignedIn)
            .and_then(|s| s.account_id.as_deref());
        let ui = self.compute_ui_state_locked(&guard, current_acct);
        let tap = self.peek_tap_locked(&mut guard, now);
        (true, ui, tap)
    }

    fn peek_tap_locked(&self, guard: &mut CoordinatorInner, now: i64) -> Option<TapRecord> {
        let tap = guard.active_tap.as_ref()?;
        let tap_deadline = tap.tapped_at_ms.saturating_add(TAP_TTL_MS);
        if (tap.expires_at_ms > 0 && tap.expires_at_ms <= now) || tap_deadline <= now {
            guard.active_tap = None;
            let _ = self.store.clear_tap();
            return None;
        }
        Some(tap.clone())
    }

    pub fn set_enabled(
        &self,
        enable: bool,
        replace: bool,
        requested_account_id: Option<&str>,
    ) -> (bool, i32) {
        let mut guard = self.inner.lock().expect("coordinator lock poisoned");
        self.absorb_external_disable_locked(&mut guard);
        let req_acct = requested_account_id
            .map(str::trim)
            .filter(|id| !id.is_empty());
        let live_acct = guard
            .live_session
            .as_ref()
            .filter(|s| s.kind == SessionKind::SignedIn)
            .and_then(|s| s.account_id.clone());

        if !enable {
            let target_opt_out = req_acct.or(live_acct.as_deref());
            if !self.persist_disable_target_locked(&mut guard, target_opt_out) {
                return (false, UI_STATE_DISABLING);
            }
            let ui = self.compute_ui_state_locked(&guard, live_acct.as_deref());
            if !guard.state_unreadable && !guard.state.pending_revokes.is_empty() {
                self.work_notify.notify_one();
            }
            return (true, ui);
        }

        if guard.state_unreadable || guard.disable_marker_unreadable {
            let ui = self.compute_ui_state_locked(&guard, live_acct.as_deref());
            return (false, ui);
        }

        let Some(account_id) = live_acct else {
            return (false, UI_STATE_SIGN_IN_REQUIRED);
        };
        if let Some(req) = req_acct {
            if req != account_id {
                let ui = self.compute_ui_state_locked(&guard, Some(account_id.as_str()));
                return (false, ui);
            }
        }
        let has_token = guard
            .live_session
            .as_ref()
            .and_then(|s| s.game_token.as_deref())
            .is_some_and(|t| !t.trim().is_empty());
        if !has_token {
            return (false, UI_STATE_SIGN_IN_REQUIRED);
        }

        guard.state.set_opted_out(&account_id, false);
        guard.permission_denied_account = None;
        guard.auto_backoff_until_ms = 0;
        guard.auto_backoff_account = None;
        guard.state_save_pending = self.store.save_state(&guard.state).is_err();

        let should_replace = replace
            || (guard.state.account_id.as_deref() == Some(account_id.as_str())
                && guard.state.status == StoredGrantStatus::Conflict);
        guard.desired_register = Some(DesiredRegister {
            account_id: account_id.clone(),
            replace: should_replace,
            expected_generation: None,
            expected_seq: guard.disable_signal_seq,
        });
        let ui = self.compute_ui_state_locked(&guard, Some(account_id.as_str()));
        self.work_notify.notify_one();
        (true, ui)
    }

    fn persist_disable_target_locked(
        &self,
        guard: &mut CoordinatorInner,
        opt_out_account: Option<&str>,
    ) -> bool {
        let tap_cleared = self.apply_disable_target_locked(guard, opt_out_account);
        if guard.state_unreadable {
            return self.store.mark_pending_disable(opt_out_account).is_ok();
        }
        let saved = self.store.save_state(&guard.state).is_ok();
        guard.state_save_pending = !saved;
        if saved && tap_cleared {
            true
        } else {
            self.store.mark_pending_disable(opt_out_account).is_ok()
        }
    }

    pub async fn reconcile(&self) {
        let _net_guard = self.network_gate.lock().await;
        for _step in 0..MAX_RECONCILE_STEPS {
            {
                let mut guard = self.inner.lock().expect("coordinator lock poisoned");
                self.absorb_external_disable_locked(&mut guard);
                if guard.state_unreadable {
                    return;
                }
                // A live session can outlast registration backoff or enter the renewal
                // window without another snapshot from the game.
                self.reconcile_live_session_locked(&mut guard, self.now_ms());
            }
            self.flush_pending_revokes_under_gate().await;
            self.drive_desired_register_under_gate().await;
            self.flush_pending_revokes_under_gate().await;

            let has_more_desired = {
                let mut guard = self.inner.lock().expect("coordinator lock poisoned");
                self.absorb_external_disable_locked(&mut guard);
                !guard.state_unreadable
                    && !guard.disable_marker_unreadable
                    && guard.desired_register.is_some()
            };
            if !has_more_desired {
                break;
            }
        }
    }

    async fn flush_pending_revokes_under_gate(&self) {
        loop {
            let next = {
                let mut guard = self.inner.lock().expect("coordinator lock poisoned");
                self.absorb_external_disable_locked(&mut guard);
                if guard.state_unreadable {
                    guard.in_flight = InFlightOp::None;
                    return;
                }
                if guard.state_save_pending {
                    guard.state_save_pending = self.store.save_state(&guard.state).is_err();
                }
                let Some(entry) = guard.state.pending_revokes.first().cloned() else {
                    guard.in_flight = InFlightOp::None;
                    return;
                };
                guard.in_flight = InFlightOp::Revoking;
                entry
            };

            let outcome = self
                .transport
                .revoke(
                    &next.installation_id,
                    &next.revoke_secret,
                    next.generation.as_deref(),
                )
                .await;

            let mut guard = self.inner.lock().expect("coordinator lock poisoned");
            guard.in_flight = InFlightOp::None;
            self.absorb_external_disable_locked(&mut guard);
            match outcome {
                RevokePollGrantOutcome::Revoked => {
                    guard.state.pending_revokes.retain(|item| {
                        !(item.installation_id == next.installation_id
                            && item.revoke_secret == next.revoke_secret)
                    });
                    if !guard.state_unreadable {
                        guard.state_save_pending = self.store.save_state(&guard.state).is_err();
                    }
                }
                RevokePollGrantOutcome::TransientError(_) => {
                    return;
                }
            }
        }
    }

    async fn drive_desired_register_under_gate(&self) {
        let (desired, claim, installation_id, cancel_rx) = {
            let mut guard = self.inner.lock().expect("coordinator lock poisoned");
            self.absorb_external_disable_locked(&mut guard);
            if guard.state_unreadable || guard.disable_marker_unreadable {
                return;
            }
            let Some(desired) = guard.desired_register.take() else {
                return;
            };
            if desired.expected_seq != guard.disable_signal_seq {
                return;
            }
            let Some(session) = guard.live_session.as_ref() else {
                return;
            };
            if session.kind != SessionKind::SignedIn
                || session.account_id.as_deref() != Some(desired.account_id.as_str())
            {
                return;
            }
            let Some(game_token) = session
                .game_token
                .as_deref()
                .map(str::trim)
                .filter(|t| !t.is_empty())
            else {
                return;
            };
            let claim = GameAccountClaimInput {
                account_id: desired.account_id.clone(),
                game_token: game_token.to_owned(),
                auth_provider: session.auth_provider.clone(),
                platform: session.platform.clone(),
                flavor: session.flavor.clone(),
            };
            guard.in_flight = InFlightOp::Registering {
                account_id: desired.account_id.clone(),
            };
            (
                desired,
                claim,
                guard.installation_id.clone(),
                self.cancel_tx.subscribe(),
            )
        };

        let notifier = Arc::clone(&self.notifier);
        let perm = tokio::task::spawn_blocking(move || notifier.request_permission())
            .await
            .unwrap_or(GhostPermissionState::NotDetermined);
        if perm != GhostPermissionState::Authorized {
            let mut guard = self.inner.lock().expect("coordinator lock poisoned");
            self.absorb_external_disable_locked(&mut guard);
            guard.in_flight = InFlightOp::None;
            if perm == GhostPermissionState::Denied
                && guard.disable_signal_seq == desired.expected_seq
            {
                guard.permission_denied_account = Some(desired.account_id);
            }
            return;
        }

        let Ok(revoke_secret) = generate_secret_token() else {
            let mut guard = self.inner.lock().expect("coordinator lock poisoned");
            guard.in_flight = InFlightOp::None;
            return;
        };
        let revoke_hash = sha256_hex(&revoke_secret);

        // Pre-stage revoke secret on disk BEFORE sending POST so interrupted responses stay revocable.
        {
            let mut guard = self.inner.lock().expect("coordinator lock poisoned");
            self.absorb_external_disable_locked(&mut guard);
            let live_still_matches = guard.live_session.as_ref().is_some_and(|s| {
                s.kind == SessionKind::SignedIn
                    && s.account_id.as_deref() == Some(desired.account_id.as_str())
            });
            if guard.state_unreadable
                || guard.disable_marker_unreadable
                || guard.disable_signal_seq != desired.expected_seq
                || !live_still_matches
                || guard.conflicts_with_observed_authority(&desired.account_id)
            {
                guard.in_flight = InFlightOp::None;
                return;
            }
            if let Some(prev_staged) = guard.state.staged_revoke.take() {
                guard.state.enqueue_revoke(prev_staged);
            }
            guard.state.staged_revoke = Some(PendingRevoke {
                installation_id: installation_id.clone(),
                revoke_secret: revoke_secret.clone(),
                generation: None,
            });
            if self.store.save_state(&guard.state).is_err() {
                guard.state.staged_revoke = None;
                guard.in_flight = InFlightOp::None;
                return;
            }
            self.absorb_external_disable_locked(&mut guard);
            if guard.disable_marker_unreadable || guard.disable_signal_seq != desired.expected_seq {
                if let Some(staged) = guard.state.staged_revoke.take() {
                    guard.state.enqueue_revoke(staged);
                    let _ = self.store.save_state(&guard.state);
                }
                guard.in_flight = InFlightOp::None;
                return;
            }
        }

        let outcome = self
            .transport
            .register(
                RegisterPollGrantInput {
                    claim,
                    installation_id: installation_id.clone(),
                    revoke_hash,
                    replace: desired.replace,
                    expected_generation: desired.expected_generation.clone(),
                },
                desired.expected_seq,
                cancel_rx,
            )
            .await;

        let now = self.now_ms();
        let mut guard = self.inner.lock().expect("coordinator lock poisoned");
        // Re-absorb any external `disable-*.pending` written while POST was in flight BEFORE clearing
        // `in_flight` or deciding commit, so account-scoped `inflight_matches` fires deterministically!
        self.absorb_external_disable_locked(&mut guard);
        guard.in_flight = InFlightOp::None;

        let live_still_matches = guard.live_session.as_ref().is_some_and(|s| {
            s.kind == SessionKind::SignedIn
                && s.account_id.as_deref() == Some(desired.account_id.as_str())
        });

        if guard.state_unreadable
            || guard.disable_marker_unreadable
            || guard.disable_signal_seq != desired.expected_seq
            || !live_still_matches
            || guard.conflicts_with_observed_authority(&desired.account_id)
            || guard.state.is_opted_out(&desired.account_id)
        {
            if let RegisterPollGrantOutcome::Registered(ok) = outcome {
                guard.state.staged_revoke = None;
                guard.state.enqueue_revoke(PendingRevoke {
                    installation_id,
                    revoke_secret,
                    generation: Some(ok.generation),
                });
            } else if let Some(staged) = guard.state.staged_revoke.take() {
                guard.state.enqueue_revoke(staged);
            }
            if !guard.state_unreadable {
                guard.state_save_pending = self.store.save_state(&guard.state).is_err();
            }
            return;
        }

        match outcome {
            RegisterPollGrantOutcome::Registered(ok) => {
                let preserve_cursor = desired.expected_generation.is_some()
                    && guard.state.account_id.as_deref() == Some(desired.account_id.as_str())
                    && guard.state.generation.as_deref() == Some(ok.generation.as_str())
                    && guard.state.cursor.is_some();
                let next_cursor = if preserve_cursor {
                    guard.state.cursor.clone()
                } else {
                    Some(ok.initial_cursor)
                };

                if let Some(old_secret) = guard.state.revoke_secret.take() {
                    if desired.expected_generation.is_none()
                        && guard.state.account_id.as_deref() != Some(desired.account_id.as_str())
                    {
                        let old_gen = guard.state.generation.take();
                        guard.state.enqueue_revoke(PendingRevoke {
                            installation_id: installation_id.clone(),
                            revoke_secret: old_secret,
                            generation: old_gen,
                        });
                    }
                }

                guard.state.staged_revoke = None;
                guard.state.status = StoredGrantStatus::Active;
                guard.state.account_id = Some(desired.account_id);
                guard.state.poll_token = Some(ok.poll_token);
                guard.state.generation = Some(ok.generation);
                guard.state.registration_version = ok.registration_version;
                guard.state.registered_at_ms = now;
                guard.state.expires_at_ms = ok.expires_at_ms;
                guard.state.poll_interval_seconds = ok.poll_interval_seconds;
                guard.state.cursor = next_cursor;
                guard.state.revoke_secret = Some(revoke_secret);
                guard.state_save_pending = self.store.save_state(&guard.state).is_err();
            }
            RegisterPollGrantOutcome::Conflict { reason } => {
                guard.state.staged_revoke = None;
                match reason.as_deref() {
                    Some("other_device_active") => {
                        guard.state.account_id = Some(desired.account_id);
                        guard.state.status = StoredGrantStatus::Conflict;
                        guard.state.poll_token = None;
                        guard.state.revoke_secret = None;
                    }
                    Some("stale_renewal") => {
                        guard.state.status = StoredGrantStatus::Invalidated;
                        guard.state.poll_token = None;
                        guard.state.generation = None;
                        guard.state.revoke_secret = None;
                        guard.auto_backoff_account = Some(desired.account_id);
                        guard.auto_backoff_until_ms = now.saturating_add(AUTO_RETRY_BACKOFF_MS);
                    }
                    _ => {
                        guard.auto_backoff_account = Some(desired.account_id);
                        guard.auto_backoff_until_ms = now.saturating_add(AUTO_RETRY_BACKOFF_MS);
                    }
                }
                guard.state_save_pending = self.store.save_state(&guard.state).is_err();
            }
            RegisterPollGrantOutcome::RejectedToken => {
                guard.state.staged_revoke = None;
                guard.auto_backoff_account = Some(desired.account_id);
                guard.auto_backoff_until_ms = now.saturating_add(AUTO_RETRY_BACKOFF_MS);
                guard.state_save_pending = self.store.save_state(&guard.state).is_err();
            }
            RegisterPollGrantOutcome::TransientError(_) | RegisterPollGrantOutcome::Cancelled => {
                if let Some(staged) = guard.state.staged_revoke.take() {
                    guard.state.enqueue_revoke(staged);
                }
                guard.auto_backoff_account = Some(desired.account_id);
                guard.auto_backoff_until_ms = now.saturating_add(AUTO_RETRY_BACKOFF_MS);
                guard.state_save_pending = self.store.save_state(&guard.state).is_err();
            }
        }
    }

    pub async fn poll_once(self: &Arc<Self>) {
        let _net_guard = self.network_gate.lock().await;
        {
            let mut guard = self.inner.lock().expect("coordinator lock poisoned");
            self.absorb_external_disable_locked(&mut guard);
            if guard.state_unreadable {
                return;
            }
        }
        self.flush_pending_revokes_under_gate().await;

        for _page in 0..MAX_DRAIN_PAGES_PER_TICK {
            let now = self.now_ms();
            let (account_id, poll_token, cursor, generation, expected_seq) = {
                let mut guard = self.inner.lock().expect("coordinator lock poisoned");
                self.absorb_external_disable_locked(&mut guard);
                if guard.state_unreadable
                    || guard.disable_marker_unreadable
                    || guard.state.status != StoredGrantStatus::Active
                {
                    return;
                }
                if guard.state.expires_at_ms <= now {
                    guard.state.status = StoredGrantStatus::Invalidated;
                    guard.state.poll_token = None;
                    guard.state_save_pending = self.store.save_state(&guard.state).is_err();
                    return;
                }
                let (Some(acct), Some(tok), Some(cur), Some(gen)) = (
                    guard.state.account_id.clone(),
                    guard.state.poll_token.clone(),
                    guard.state.cursor.clone(),
                    guard.state.generation.clone(),
                ) else {
                    return;
                };
                if guard.conflicts_with_observed_authority(&acct) {
                    return;
                }
                (acct, tok, cur, gen, guard.disable_signal_seq)
            };

            let outcome = self.transport.poll(&poll_token, &cursor).await;
            let now_after = self.now_ms();

            match outcome {
                PollInboxOutcome::Unauthorized => {
                    let mut guard = self.inner.lock().expect("coordinator lock poisoned");
                    self.absorb_external_disable_locked(&mut guard);
                    if !guard.state_unreadable
                        && guard.disable_signal_seq == expected_seq
                        && guard.state.generation.as_deref() == Some(generation.as_str())
                        && guard.state.poll_token.as_deref() == Some(poll_token.as_str())
                    {
                        guard.state.status = StoredGrantStatus::Invalidated;
                        guard.state.poll_token = None;
                        guard.state.revoke_secret = None;
                        guard.active_tap = None;
                        let _ = self.store.clear_tap();
                        guard.state_save_pending = self.store.save_state(&guard.state).is_err();
                    }
                    return;
                }
                PollInboxOutcome::TransientError(_) => {
                    let mut guard = self.inner.lock().expect("coordinator lock poisoned");
                    self.absorb_external_disable_locked(&mut guard);
                    return;
                }
                PollInboxOutcome::Ok(page) => {
                    let today = utc_day_string(now_after);
                    let should_notify_item = page
                        .latest
                        .as_ref()
                        .filter(|item| item.expires_at_ms > now_after)
                        .cloned();

                    let quota_allows = {
                        let mut guard = self.inner.lock().expect("coordinator lock poisoned");
                        self.absorb_external_disable_locked(&mut guard);
                        if !guard.authorizes_poll(&account_id, &generation, expected_seq) {
                            return;
                        }
                        guard.state.quota_used_for(&account_id, &today) < DAILY_NOTIFICATION_QUOTA
                    };

                    let mut posted = false;
                    if let Some(item) = should_notify_item.filter(|_| quota_allows) {
                        let coord = Arc::clone(self);
                        let account = account_id.clone();
                        let grant = generation.clone();
                        let delivery = tokio::task::spawn_blocking(move || {
                            if coord.notifier.permission_state() != GhostPermissionState::Authorized
                            {
                                return false;
                            }
                            // Serialize the final admission and OS submission with toggles and
                            // account changes. Permission checks above can block without the lock.
                            let mut guard = coord.inner.lock().expect("coordinator lock poisoned");
                            coord.absorb_external_disable_locked(&mut guard);
                            let now = coord.now_ms();
                            if !guard.authorizes_poll(&account, &grant, expected_seq)
                                || guard.state.expires_at_ms <= now
                                || item.expires_at_ms <= now
                            {
                                return false;
                            }
                            let payload = GhostNotificationPayload {
                                locator: item.id,
                                account_id: account,
                                expires_at_ms: item.expires_at_ms,
                                locale: guard.state.notification_locale().to_owned(),
                            };
                            let click_coord = Arc::downgrade(&coord);
                            let on_click = Arc::new(move |click| {
                                if let Some(coord) = click_coord.upgrade() {
                                    coord.handle_notification_click(click);
                                }
                            });
                            coord.notifier.post_notification(&payload, on_click).is_ok()
                        })
                        .await;
                        if !matches!(delivery, Ok(true)) {
                            // Failed or cancelled delivery leaves both cursor and quota untouched.
                            return;
                        }
                        posted = true;
                    }

                    let mut guard = self.inner.lock().expect("coordinator lock poisoned");
                    self.absorb_external_disable_locked(&mut guard);
                    if !guard.authorizes_poll(&account_id, &generation, expected_seq) {
                        return;
                    }
                    if posted {
                        guard.state.record_quota_used(&account_id, &today);
                    }
                    guard.state.cursor = Some(page.next_cursor);
                    guard.state_save_pending = self.store.save_state(&guard.state).is_err();

                    if !page.has_more {
                        return;
                    }
                }
            }
        }
    }
}

fn utc_day_string(unix_ms: i64) -> String {
    let secs = unix_ms.div_euclid(1000);
    match OffsetDateTime::from_unix_timestamp(secs) {
        Ok(dt) => dt
            .date()
            .format(&Iso8601::DATE)
            .unwrap_or_else(|_| "1970-01-01".to_owned()),
        Err(_) => "1970-01-01".to_owned(),
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::ghost_push::{
        engine::{BoxFuture, PollInboxItem, PollInboxSuccess, RegisterPollGrantSuccess},
        notifier::NotificationClickCallback,
        run_poll_worker_loop,
        store::{AesGcmCipher, SecretCipher},
    };
    use std::{
        collections::VecDeque,
        sync::{
            atomic::{AtomicBool, AtomicI64, AtomicUsize, Ordering},
            Condvar,
        },
        time::Duration,
    };
    use tokio::sync::oneshot;

    type PostedNotification = (GhostNotificationPayload, NotificationClickCallback);

    struct BlockingGate {
        entered: Notify,
        released: Mutex<bool>,
        cvar: Condvar,
    }

    impl BlockingGate {
        fn new() -> Arc<Self> {
            Arc::new(Self {
                entered: Notify::new(),
                released: Mutex::new(false),
                cvar: Condvar::new(),
            })
        }

        fn enter_and_wait(&self) {
            self.entered.notify_one();
            let mut guard = self.released.lock().unwrap();
            while !*guard {
                guard = self.cvar.wait(guard).unwrap();
            }
        }

        fn release(&self) {
            let mut guard = self.released.lock().unwrap();
            *guard = true;
            self.cvar.notify_all();
        }
    }

    struct FakeNotifier {
        permission: Mutex<GhostPermissionState>,
        fail_post: AtomicBool,
        posted: Mutex<Vec<PostedNotification>>,
        block_permission_gate: Mutex<Option<Arc<BlockingGate>>>,
        block_post_gate: Mutex<Option<Arc<BlockingGate>>>,
    }

    impl FakeNotifier {
        fn new() -> Self {
            Self {
                permission: Mutex::new(GhostPermissionState::Authorized),
                fail_post: AtomicBool::new(false),
                posted: Mutex::new(Vec::new()),
                block_permission_gate: Mutex::new(None),
                block_post_gate: Mutex::new(None),
            }
        }
    }

    impl GhostNotifier for FakeNotifier {
        fn permission_state(&self) -> GhostPermissionState {
            let gate = self.block_permission_gate.lock().unwrap().take();
            if let Some(gate) = gate {
                gate.enter_and_wait();
            }
            *self.permission.lock().unwrap()
        }

        fn request_permission(&self) -> GhostPermissionState {
            *self.permission.lock().unwrap()
        }

        fn post_notification(
            &self,
            payload: &GhostNotificationPayload,
            on_click: NotificationClickCallback,
        ) -> anyhow::Result<()> {
            if let Some(gate) = self.block_post_gate.lock().unwrap().take() {
                gate.enter_and_wait();
            }
            if self.fail_post.load(Ordering::SeqCst) {
                anyhow::bail!("simulated notification delivery failure");
            }
            self.posted
                .lock()
                .unwrap()
                .push((payload.clone(), on_click));
            Ok(())
        }
    }

    #[derive(Default)]
    struct FakeLauncher {
        launched: Mutex<Vec<PathBuf>>,
    }

    impl GameFocusLauncher for FakeLauncher {
        fn focus_or_launch(&self, game_path: &Path) -> anyhow::Result<()> {
            self.launched.lock().unwrap().push(game_path.to_path_buf());
            Ok(())
        }
    }

    struct FakeTransport {
        register_calls: Mutex<Vec<RegisterPollGrantInput>>,
        revoke_calls: Mutex<Vec<(String, String, Option<String>)>>,
        poll_calls: Mutex<Vec<(String, String)>>,
        register_queue: Mutex<VecDeque<RegisterPollGrantOutcome>>,
        poll_queue: Mutex<VecDeque<PollInboxOutcome>>,
        next_revoke: Mutex<RevokePollGrantOutcome>,
        block_register_notify: Option<(Arc<Notify>, Arc<Notify>)>,
        ignore_cancel_in_register: AtomicBool,
        block_poll_notify: Option<(Arc<Notify>, Arc<Notify>)>,
        default_poll_interval_seconds: AtomicI64,
    }

    impl FakeTransport {
        fn new() -> Self {
            Self {
                register_calls: Mutex::new(Vec::new()),
                revoke_calls: Mutex::new(Vec::new()),
                poll_calls: Mutex::new(Vec::new()),
                register_queue: Mutex::new(VecDeque::new()),
                poll_queue: Mutex::new(VecDeque::new()),
                next_revoke: Mutex::new(RevokePollGrantOutcome::Revoked),
                block_register_notify: None,
                ignore_cancel_in_register: AtomicBool::new(false),
                block_poll_notify: None,
                default_poll_interval_seconds: AtomicI64::new(900),
            }
        }

        fn push_register(&self, outcome: RegisterPollGrantOutcome) {
            self.register_queue.lock().unwrap().push_back(outcome);
        }

        fn push_poll(&self, outcome: PollInboxOutcome) {
            self.poll_queue.lock().unwrap().push_back(outcome);
        }
    }

    impl PollTransport for FakeTransport {
        fn register<'a>(
            &'a self,
            input: RegisterPollGrantInput,
            expected_cancel_seq: u64,
            mut cancel_rx: watch::Receiver<u64>,
        ) -> BoxFuture<'a, RegisterPollGrantOutcome> {
            Box::pin(async move {
                let ignore_cancel = self.ignore_cancel_in_register.load(Ordering::SeqCst);
                if !ignore_cancel && *cancel_rx.borrow_and_update() != expected_cancel_seq {
                    return RegisterPollGrantOutcome::Cancelled;
                }
                if let Some((entered, release)) = &self.block_register_notify {
                    entered.notify_one();
                    if ignore_cancel {
                        release.notified().await;
                    } else {
                        tokio::select! {
                            biased;
                            _ = cancel_rx.changed() => return RegisterPollGrantOutcome::Cancelled,
                            _ = release.notified() => {}
                        }
                    }
                }
                let acct_tag = input.claim.account_id.clone();
                self.register_calls.lock().unwrap().push(input);
                let interval =
                    u64::try_from(self.default_poll_interval_seconds.load(Ordering::SeqCst))
                        .unwrap_or(900);
                self.register_queue
                    .lock()
                    .unwrap()
                    .pop_front()
                    .unwrap_or_else(|| {
                        let mut gen = format!("GEN_{acct_tag}_");
                        while gen.len() < 22 {
                            gen.push('G');
                        }
                        gen.truncate(22);
                        RegisterPollGrantOutcome::Registered(RegisterPollGrantSuccess {
                            poll_token: format!(
                                "bppp1.{acct_tag}{}",
                                "T".repeat(43 - acct_tag.len().min(40))
                            ),
                            generation: gen,
                            registration_version: 1,
                            expires_at_ms: 1_800_000_000_000 + 30 * 86_400_000,
                            poll_interval_seconds: interval,
                            initial_cursor: "p1.0.init".to_owned(),
                        })
                    })
            })
        }

        fn revoke<'a>(
            &'a self,
            installation_id: &'a str,
            revoke_secret: &'a str,
            generation: Option<&'a str>,
        ) -> BoxFuture<'a, RevokePollGrantOutcome> {
            Box::pin(async move {
                self.revoke_calls.lock().unwrap().push((
                    installation_id.to_owned(),
                    revoke_secret.to_owned(),
                    generation.map(str::to_owned),
                ));
                self.next_revoke.lock().unwrap().clone()
            })
        }

        fn poll<'a>(
            &'a self,
            poll_token: &'a str,
            cursor: &'a str,
        ) -> BoxFuture<'a, PollInboxOutcome> {
            Box::pin(async move {
                if let Some((entered, release)) = &self.block_poll_notify {
                    entered.notify_one();
                    release.notified().await;
                }
                self.poll_calls
                    .lock()
                    .unwrap()
                    .push((poll_token.to_owned(), cursor.to_owned()));
                self.poll_queue
                    .lock()
                    .unwrap()
                    .pop_front()
                    .unwrap_or_else(|| {
                        PollInboxOutcome::Ok(PollInboxSuccess {
                            latest: None,
                            next_cursor: cursor.to_owned(),
                            has_more: false,
                        })
                    })
            })
        }
    }

    struct ToggleableCipher {
        inner: AesGcmCipher,
        fail_open: Arc<AtomicBool>,
    }

    impl SecretCipher for ToggleableCipher {
        fn seal(&self, plaintext: &[u8]) -> anyhow::Result<Vec<u8>> {
            self.inner.seal(plaintext)
        }

        fn open(&self, ciphertext: &[u8]) -> anyhow::Result<Vec<u8>> {
            if self.fail_open.load(Ordering::SeqCst) {
                anyhow::bail!("simulated temporarily locked Keychain / unreadable cipher");
            }
            self.inner.open(ciphertext)
        }
    }

    fn signed_in(account_id: &str, upload_eligible: bool) -> DesktopSessionSnapshot {
        DesktopSessionSnapshot {
            kind: SessionKind::SignedIn,
            account_id: Some(account_id.to_owned()),
            game_token: Some("live-sdk-token".to_owned()),
            auth_provider: "sdk".to_owned(),
            platform: None,
            flavor: None,
            upload_eligible,
            game_path: Some("/Games/TheBazaar".to_owned()),
            locale: Some("zh-Hans".to_owned()),
        }
    }

    fn pending_notification() -> PollInboxOutcome {
        PollInboxOutcome::Ok(PollInboxSuccess {
            latest: Some(PollInboxItem {
                id: "K".repeat(22),
                seq: 37,
                created_at_ms: 1_799_999_960_000,
                expires_at_ms: 1_800_000_900_000,
            }),
            next_cursor: "p1.37.next".to_owned(),
            has_more: false,
        })
    }

    #[tokio::test]
    async fn restart_without_game_uses_last_accepted_locale_even_after_locale_only_change() {
        let dir = tempfile::tempdir().unwrap();
        let store = Arc::new(GhostPushStore::new(
            dir.path().to_path_buf(),
            Box::new(AesGcmCipher::new_random().unwrap()),
        ));
        let transport = Arc::new(FakeTransport::new());
        let notifier = Arc::new(FakeNotifier::new());
        let start = || {
            GhostPushCoordinator::new(
                store.clone(),
                transport.clone(),
                notifier.clone(),
                Arc::new(FakeLauncher::default()),
                Arc::new(|_| true),
                Arc::new(|| 1_800_000_000_000),
            )
            .unwrap()
        };

        for locale in ["en", "zh-Hant", "zh-Hans"] {
            let coord = start();
            let mut session = signed_in("acct-L", true);
            session.locale = Some(locale.into());
            assert!(coord.sync_session(session.clone()).0);
            coord.reconcile().await;
            session.locale = Some("  ".into());
            assert!(coord.sync_session(session).0);
            drop(coord);

            transport.push_poll(pending_notification());
            start().poll_once().await;
            let (payload, _) = notifier.posted.lock().unwrap().pop().unwrap();
            assert_eq!(payload.locale, locale);
        }
        assert_eq!(transport.register_calls.lock().unwrap().len(), 1);
    }

    #[tokio::test]
    async fn worker_retries_then_renews_without_new_snapshots_and_forgets_signed_out_session() {
        let dir = tempfile::tempdir().unwrap();
        let store = Arc::new(GhostPushStore::new(
            dir.path().to_path_buf(),
            Box::new(AesGcmCipher::new_random().unwrap()),
        ));
        let transport = Arc::new(FakeTransport::new());
        let now = Arc::new(AtomicI64::new(1_800_000_000_000));
        let clock = now.clone();
        let coord = GhostPushCoordinator::new(
            store.clone(),
            transport.clone(),
            Arc::new(FakeNotifier::new()),
            Arc::new(FakeLauncher::default()),
            Arc::new(|_| true),
            Arc::new(move || clock.load(Ordering::SeqCst)),
        )
        .unwrap();
        transport.push_register(RegisterPollGrantOutcome::TransientError("503".into()));
        coord.sync_session(signed_in("acct-R", true));
        coord.reconcile().await;
        now.store(1_800_000_059_999, Ordering::SeqCst);
        coord.reconcile().await;
        assert_eq!(transport.register_calls.lock().unwrap().len(), 1);

        now.store(1_800_000_060_000, Ordering::SeqCst);
        coord.reconcile().await;
        assert_eq!(transport.register_calls.lock().unwrap().len(), 2);
        let generation = store.load_state().unwrap().generation.unwrap();
        now.store(1_800_000_000_000 + 8 * 86_400_000, Ordering::SeqCst);
        coord.reconcile().await;
        {
            let calls = transport.register_calls.lock().unwrap();
            assert_eq!(calls.len(), 3);
            assert_eq!(
                calls[2].expected_generation.as_deref(),
                Some(generation.as_str())
            );
            assert!(!calls[2].replace);
        }

        store.mark_pending_disable(None).unwrap();
        coord.reconcile().await;
        coord.reconcile().await;
        assert!(!store.has_pending_disable());
        assert_eq!(transport.register_calls.lock().unwrap().len(), 3);
        assert_eq!(coord.read_ui_state(None), UI_STATE_SIGN_IN_REQUIRED);
        assert_eq!(store.load_state().unwrap().status, StoredGrantStatus::None);

        coord.sync_session(signed_in("acct-S", true));
        coord.reconcile().await;
        assert_eq!(
            transport.register_calls.lock().unwrap()[3].claim.account_id,
            "acct-S"
        );
    }

    #[tokio::test]
    async fn truncated_opt_out_during_permission_check_blocks_delivery_until_repaired() {
        let dir = tempfile::tempdir().unwrap();
        let store = Arc::new(GhostPushStore::new(
            dir.path().to_path_buf(),
            Box::new(AesGcmCipher::new_random().unwrap()),
        ));
        let transport = Arc::new(FakeTransport::new());
        let notifier = Arc::new(FakeNotifier::new());
        let coord = GhostPushCoordinator::new(
            store.clone(),
            transport.clone(),
            notifier.clone(),
            Arc::new(FakeLauncher::default()),
            Arc::new(|_| true),
            Arc::new(|| 1_800_000_000_000),
        )
        .unwrap();
        coord.sync_session(signed_in("acct-D", true));
        coord.reconcile().await;
        let before = store.load_state().unwrap();
        let permission = BlockingGate::new();
        *notifier.block_permission_gate.lock().unwrap() = Some(permission.clone());
        transport.push_poll(pending_notification());
        let worker = coord.clone();
        let poll = tokio::spawn(async move { worker.poll_once().await });
        permission.entered.notified().await;
        let marker = dir.path().join("disable-37.pending");
        std::fs::write(&marker, r#"{"opt_out_account_id":"acct-D"#).unwrap();
        permission.release();
        poll.await.unwrap();
        assert!(notifier.posted.lock().unwrap().is_empty());
        assert!(marker.exists());
        assert_eq!(store.load_state().unwrap(), before);

        std::fs::write(&marker, r#"{"opt_out_account_id":"acct-D"}"#).unwrap();
        coord.reconcile().await;
        assert!(!marker.exists());
        assert!(store.load_state().unwrap().is_opted_out("acct-D"));
        assert_eq!(transport.register_calls.lock().unwrap().len(), 1);
    }

    #[tokio::test]
    async fn account_switch_cancels_pending_delivery_and_waits_for_admitted_post() {
        let dir = tempfile::tempdir().unwrap();
        let store = Arc::new(GhostPushStore::new(
            dir.path().to_path_buf(),
            Box::new(AesGcmCipher::new_random().unwrap()),
        ));
        let transport = Arc::new(FakeTransport::new());
        let notifier = Arc::new(FakeNotifier::new());
        let coord = GhostPushCoordinator::new(
            store,
            transport.clone(),
            notifier.clone(),
            Arc::new(FakeLauncher::default()),
            Arc::new(|_| true),
            Arc::new(|| 1_800_000_000_000),
        )
        .unwrap();
        coord.sync_session(signed_in("acct-A", true));
        coord.reconcile().await;

        let permission = BlockingGate::new();
        *notifier.block_permission_gate.lock().unwrap() = Some(permission.clone());
        transport.push_poll(pending_notification());
        let worker = coord.clone();
        let poll = tokio::spawn(async move { worker.poll_once().await });
        permission.entered.notified().await;
        coord.sync_session(signed_in("acct-B", true));
        permission.release();
        poll.await.unwrap();
        assert!(notifier.posted.lock().unwrap().is_empty());
        coord.reconcile().await;

        // The other ordering: a switch may not complete while the OS is accepting B's post.
        let posting = BlockingGate::new();
        *notifier.block_post_gate.lock().unwrap() = Some(posting.clone());
        transport.push_poll(pending_notification());
        let worker = coord.clone();
        let poll = tokio::spawn(async move { worker.poll_once().await });
        posting.entered.notified().await;
        let (started, ready) = oneshot::channel();
        let mut switch = tokio::task::spawn_blocking(move || {
            started.send(()).unwrap();
            coord.sync_session(signed_in("acct-C", true))
        });
        ready.await.unwrap();
        let early = tokio::time::timeout(Duration::from_millis(150), &mut switch).await;
        posting.release();
        assert!(
            early.is_err(),
            "account changed before OS submission finished"
        );
        assert!(switch.await.unwrap().0);
        poll.await.unwrap();
        let posted = notifier.posted.lock().unwrap();
        assert_eq!(posted.len(), 1);
        assert_eq!(posted[0].0.account_id, "acct-B");
    }

    #[tokio::test(flavor = "multi_thread", worker_threads = 2)]
    async fn auto_enables_on_upload_eligible_signin_respects_manual_opt_out_and_routes_click_to_tap(
    ) {
        let dir = tempfile::tempdir().unwrap();
        let clock = Arc::new(AtomicI64::new(1_800_000_000_000));
        let clock_fn = {
            let clock = Arc::clone(&clock);
            Arc::new(move || clock.load(Ordering::SeqCst))
        };
        let store = Arc::new(GhostPushStore::new(
            dir.path().to_path_buf(),
            Box::new(AesGcmCipher::new_random().unwrap()),
        ));
        let transport = Arc::new(FakeTransport::new());
        let notifier = Arc::new(FakeNotifier::new());
        let launcher = Arc::new(FakeLauncher::default());

        let coord = GhostPushCoordinator::new(
            Arc::clone(&store),
            transport.clone(),
            notifier.clone(),
            launcher.clone(),
            Arc::new(|p| p == Path::new("/Games/TheBazaar")),
            clock_fn,
        )
        .unwrap();

        let (_, ui_ptr, _) = coord.sync_session(signed_in("9001", false));
        assert_eq!(ui_ptr, UI_STATE_DISABLED);
        coord.reconcile().await;
        assert_eq!(transport.register_calls.lock().unwrap().len(), 0);

        let (_, ui_enabling, _) = coord.sync_session(signed_in("9001", true));
        assert_eq!(ui_enabling, UI_STATE_ENABLING);
        coord.reconcile().await;
        assert_eq!(transport.register_calls.lock().unwrap().len(), 1);
        assert_eq!(coord.read_ui_state(Some("9001")), UI_STATE_ENABLED);

        let raw_cipher = std::fs::read(dir.path().join("credentials.enc")).unwrap();
        let raw_lossy = String::from_utf8_lossy(&raw_cipher);
        assert!(!raw_lossy.contains("bppp1."));
        assert!(!raw_lossy.contains("live-sdk-token"));

        let loc1 = "L".repeat(22);
        let today = utc_day_string(1_800_000_000_000);
        transport.push_poll(PollInboxOutcome::Ok(PollInboxSuccess {
            latest: Some(PollInboxItem {
                id: loc1.clone(),
                seq: 1,
                created_at_ms: 1_800_000_000_100,
                expires_at_ms: 1_800_000_900_000,
            }),
            next_cursor: "p1.1.after1".to_owned(),
            has_more: false,
        }));
        notifier.fail_post.store(true, Ordering::SeqCst);
        coord.poll_once().await;
        assert_eq!(
            store.load_state().unwrap().cursor.as_deref(),
            Some("p1.0.init")
        );
        assert_eq!(
            store.load_state().unwrap().quota_used_for("9001", &today),
            0
        );

        notifier.fail_post.store(false, Ordering::SeqCst);
        transport.push_poll(PollInboxOutcome::Ok(PollInboxSuccess {
            latest: Some(PollInboxItem {
                id: loc1.clone(),
                seq: 1,
                created_at_ms: 1_800_000_000_100,
                expires_at_ms: 1_800_000_900_000,
            }),
            next_cursor: "p1.1.after1".to_owned(),
            has_more: false,
        }));
        coord.poll_once().await;
        assert_eq!(
            store.load_state().unwrap().cursor.as_deref(),
            Some("p1.1.after1")
        );
        assert_eq!(
            store.load_state().unwrap().quota_used_for("9001", &today),
            1
        );
        assert!(coord.peek_tap().is_none());

        let (posted_payload, click_cb) = notifier.posted.lock().unwrap()[0].clone();
        assert_eq!(posted_payload.locator, loc1);
        click_cb(GhostNotificationClick {
            locator: posted_payload.locator,
            account_id: posted_payload.account_id,
            expires_at_ms: posted_payload.expires_at_ms,
        });

        let tap = coord.peek_tap().expect("tap must be recorded after click");
        assert_eq!(tap.locator, loc1);
        assert_eq!(launcher.launched.lock().unwrap().len(), 1);

        assert!(coord.ack_tap("wrong-tap-id"));
        assert!(coord.peek_tap().is_some());
        assert!(coord.ack_tap(&tap.tap_id));
        assert!(coord.peek_tap().is_none());

        let (accepted, _) = coord.set_enabled(false, false, Some("9001"));
        assert!(accepted);
        coord.reconcile().await;
        assert_eq!(transport.revoke_calls.lock().unwrap().len(), 1);
        assert_eq!(coord.read_ui_state(Some("9001")), UI_STATE_DISABLED);

        coord.sync_session(signed_in("9001", true));
        coord.reconcile().await;
        assert_eq!(transport.register_calls.lock().unwrap().len(), 1);
        assert_eq!(coord.read_ui_state(Some("9001")), UI_STATE_DISABLED);

        let (accepted_on, _) = coord.set_enabled(true, false, Some("9001"));
        assert!(accepted_on);
        coord.reconcile().await;
        assert_eq!(transport.register_calls.lock().unwrap().len(), 2);
        assert_eq!(
            store.load_state().unwrap().quota_used_for("9001", &today),
            1
        );
    }

    #[tokio::test(flavor = "multi_thread", worker_threads = 2)]
    async fn only_other_device_active_409_enters_conflict_while_installation_in_use_recovers_after_backoff(
    ) {
        let dir = tempfile::tempdir().unwrap();
        let clock = Arc::new(AtomicI64::new(1_800_000_000_000));
        let clock_fn = {
            let clock = Arc::clone(&clock);
            Arc::new(move || clock.load(Ordering::SeqCst))
        };
        let store = Arc::new(GhostPushStore::new(
            dir.path().to_path_buf(),
            Box::new(AesGcmCipher::new_random().unwrap()),
        ));
        let transport = Arc::new(FakeTransport::new());
        transport.push_register(RegisterPollGrantOutcome::Conflict {
            reason: Some("installation_in_use".to_owned()),
        });
        let coord = GhostPushCoordinator::new(
            store,
            transport.clone(),
            Arc::new(FakeNotifier::new()),
            Arc::new(FakeLauncher::default()),
            Arc::new(|_| true),
            clock_fn,
        )
        .unwrap();

        coord.sync_session(signed_in("9002", true));
        coord.reconcile().await;
        assert_eq!(coord.read_ui_state(Some("9002")), UI_STATE_DISABLED);

        clock.store(1_800_000_030_000, Ordering::SeqCst);
        coord.sync_session(signed_in("9002", true));
        coord.reconcile().await;
        assert_eq!(transport.register_calls.lock().unwrap().len(), 1);

        transport.push_register(RegisterPollGrantOutcome::Conflict {
            reason: Some("other_device_active".to_owned()),
        });
        clock.store(1_800_000_061_000, Ordering::SeqCst);
        coord.sync_session(signed_in("9002", true));
        coord.reconcile().await;
        assert_eq!(
            coord.read_ui_state(Some("9002")),
            UI_STATE_CONFLICT_OTHER_DEVICE
        );

        clock.store(1_800_000_200_000, Ordering::SeqCst);
        coord.sync_session(signed_in("9002", true));
        coord.reconcile().await;
        assert_eq!(transport.register_calls.lock().unwrap().len(), 2);

        coord.set_enabled(true, false, Some("9002"));
        coord.reconcile().await;
        assert_eq!(transport.register_calls.lock().unwrap().len(), 3);
        assert!(transport.register_calls.lock().unwrap()[2].replace);
        assert_eq!(coord.read_ui_state(Some("9002")), UI_STATE_ENABLED);
    }

    #[tokio::test(flavor = "multi_thread", worker_threads = 2)]
    async fn sign_out_during_inflight_register_cancels_post_and_flushes_prestaged_revoke() {
        let dir = tempfile::tempdir().unwrap();
        let store = Arc::new(GhostPushStore::new(
            dir.path().to_path_buf(),
            Box::new(AesGcmCipher::new_random().unwrap()),
        ));
        let entered = Arc::new(Notify::new());
        let release = Arc::new(Notify::new());
        let mut raw_transport = FakeTransport::new();
        raw_transport.block_register_notify = Some((Arc::clone(&entered), Arc::clone(&release)));
        let transport = Arc::new(raw_transport);
        let coord = GhostPushCoordinator::new(
            Arc::clone(&store),
            transport.clone(),
            Arc::new(FakeNotifier::new()),
            Arc::new(FakeLauncher::default()),
            Arc::new(|_| true),
            Arc::new(|| 1_800_000_000_000),
        )
        .unwrap();

        coord.sync_session(signed_in("9003", true));
        let coord_bg = Arc::clone(&coord);
        let handle = tokio::spawn(async move {
            coord_bg.reconcile().await;
        });

        entered.notified().await;
        coord.sync_session(DesktopSessionSnapshot {
            kind: SessionKind::SignedOut,
            account_id: None,
            game_token: None,
            auth_provider: "sdk".to_owned(),
            platform: None,
            flavor: None,
            upload_eligible: true,
            game_path: None,
            locale: None,
        });
        handle.await.unwrap();
        coord.reconcile().await;

        let count = AtomicUsize::new(transport.register_calls.lock().unwrap().len());
        assert_eq!(count.load(Ordering::SeqCst), 0);
        let revokes = transport.revoke_calls.lock().unwrap();
        assert_eq!(revokes.len(), 1);
        assert!(revokes[0].2.is_none());
        assert!(!store.has_pending_disable());
        assert_eq!(store.load_state().unwrap().status, StoredGrantStatus::None);
    }

    #[tokio::test(flavor = "multi_thread", worker_threads = 2)]
    async fn external_disable_written_during_inflight_post_or_poll_is_never_lost_and_posts_zero_notifications(
    ) {
        let dir = tempfile::tempdir().unwrap();
        let store = Arc::new(GhostPushStore::new(
            dir.path().to_path_buf(),
            Box::new(AesGcmCipher::new_random().unwrap()),
        ));
        let entered_reg = Arc::new(Notify::new());
        let release_reg = Arc::new(Notify::new());
        let entered_poll = Arc::new(Notify::new());
        let release_poll = Arc::new(Notify::new());
        let mut raw_transport = FakeTransport::new();
        raw_transport.block_register_notify =
            Some((Arc::clone(&entered_reg), Arc::clone(&release_reg)));
        raw_transport.ignore_cancel_in_register = AtomicBool::new(true);
        raw_transport.block_poll_notify =
            Some((Arc::clone(&entered_poll), Arc::clone(&release_poll)));
        let transport = Arc::new(raw_transport);
        let notifier = Arc::new(FakeNotifier::new());
        let coord = GhostPushCoordinator::new(
            Arc::clone(&store),
            transport.clone(),
            notifier.clone(),
            Arc::new(FakeLauncher::default()),
            Arc::new(|_| true),
            Arc::new(|| 1_800_000_000_000),
        )
        .unwrap();

        coord.sync_session(signed_in("9008", true));
        let coord_reg = Arc::clone(&coord);
        let reg_task = tokio::spawn(async move {
            coord_reg.reconcile().await;
        });
        entered_reg.notified().await;

        store.mark_pending_disable(Some("9008")).unwrap();
        release_reg.notify_one();
        reg_task.await.unwrap();

        assert!(!store.has_pending_disable());
        assert_eq!(store.load_state().unwrap().status, StoredGrantStatus::None);
        assert!(store.load_state().unwrap().is_opted_out("9008"));
        assert_eq!(transport.revoke_calls.lock().unwrap().len(), 1);
        assert!(transport.revoke_calls.lock().unwrap()[0].2.is_some());

        transport
            .ignore_cancel_in_register
            .store(false, Ordering::SeqCst);
        let (_, ui_9009, _) = coord.sync_session(signed_in("9009", true));
        assert_eq!(ui_9009, UI_STATE_ENABLING);
        let coord_reg2 = Arc::clone(&coord);
        let reg_task2 = tokio::spawn(async move {
            coord_reg2.reconcile().await;
        });
        entered_reg.notified().await;
        release_reg.notify_one();
        reg_task2.await.unwrap();
        assert_eq!(coord.read_ui_state(Some("9009")), UI_STATE_ENABLED);

        transport.push_poll(PollInboxOutcome::Ok(PollInboxSuccess {
            latest: Some(PollInboxItem {
                id: "M".repeat(22),
                seq: 5,
                created_at_ms: 1_800_000_000_100,
                expires_at_ms: 1_800_000_900_000,
            }),
            next_cursor: "p1.5.after5".to_owned(),
            has_more: false,
        }));
        let coord_poll = Arc::clone(&coord);
        let poll_task = tokio::spawn(async move {
            coord_poll.poll_once().await;
        });
        entered_poll.notified().await;

        store.mark_pending_disable(Some("9009")).unwrap();
        release_poll.notify_one();
        poll_task.await.unwrap();
        coord.reconcile().await;

        assert_eq!(notifier.posted.lock().unwrap().len(), 0);
        assert_eq!(store.load_state().unwrap().status, StoredGrantStatus::None);
        assert!(store.load_state().unwrap().is_opted_out("9009"));
        assert_eq!(transport.revoke_calls.lock().unwrap().len(), 2);
    }

    #[tokio::test(flavor = "multi_thread", worker_threads = 2)]
    async fn account_switch_during_initial_inflight_register_revokes_a_and_activates_b_on_single_sync(
    ) {
        let dir = tempfile::tempdir().unwrap();
        let store = Arc::new(GhostPushStore::new(
            dir.path().to_path_buf(),
            Box::new(AesGcmCipher::new_random().unwrap()),
        ));
        let entered = Arc::new(Notify::new());
        let release = Arc::new(Notify::new());
        let mut raw_transport = FakeTransport::new();
        raw_transport.block_register_notify = Some((Arc::clone(&entered), Arc::clone(&release)));
        raw_transport.ignore_cancel_in_register = AtomicBool::new(true);
        let transport = Arc::new(raw_transport);
        let coord = GhostPushCoordinator::new(
            Arc::clone(&store),
            transport.clone(),
            Arc::new(FakeNotifier::new()),
            Arc::new(FakeLauncher::default()),
            Arc::new(|_| true),
            Arc::new(|| 1_800_000_000_000),
        )
        .unwrap();

        coord.sync_session(signed_in("acct-A", true));
        let coord_bg = Arc::clone(&coord);
        let reconcile_task = tokio::spawn(async move {
            coord_bg.reconcile().await;
        });
        entered.notified().await;

        coord.sync_session(signed_in("acct-B", true));
        release.notify_one();
        entered.notified().await;
        release.notify_one();
        reconcile_task.await.unwrap();

        let saved = store.load_state().unwrap();
        assert_eq!(saved.status, StoredGrantStatus::Active);
        assert_eq!(saved.account_id.as_deref(), Some("acct-B"));
        assert_eq!(coord.read_ui_state(Some("acct-B")), UI_STATE_ENABLED);

        let revokes = transport.revoke_calls.lock().unwrap();
        assert_eq!(revokes.len(), 1);
        assert!(revokes[0]
            .2
            .as_deref()
            .unwrap_or_default()
            .starts_with("GEN_acct-A_"));

        let (late_ok, ui_b) = coord.set_enabled(false, false, Some("acct-A"));
        assert!(late_ok);
        assert_eq!(ui_b, UI_STATE_ENABLED);
        assert!(store.load_state().unwrap().is_opted_out("acct-A"));
        assert_eq!(
            store.load_state().unwrap().account_id.as_deref(),
            Some("acct-B")
        );
    }

    #[tokio::test(flavor = "multi_thread", worker_threads = 4)]
    async fn concurrent_empty_queue_reconcile_session_sync_and_worker_shutdown_never_deadlock() {
        let dir = tempfile::tempdir().unwrap();
        let store = Arc::new(GhostPushStore::new(
            dir.path().to_path_buf(),
            Box::new(AesGcmCipher::new_random().unwrap()),
        ));
        let transport = Arc::new(FakeTransport::new());
        let coord = GhostPushCoordinator::new(
            Arc::clone(&store),
            transport,
            Arc::new(FakeNotifier::new()),
            Arc::new(FakeLauncher::default()),
            Arc::new(|_| true),
            Arc::new(|| 1_800_000_000_000),
        )
        .unwrap();

        let (shutdown_tx, shutdown_rx) = oneshot::channel();
        let worker = tokio::spawn(run_poll_worker_loop(Arc::clone(&coord), shutdown_rx));

        let c1 = Arc::clone(&coord);
        let t_reconcile = tokio::spawn(async move {
            for _ in 0..80 {
                c1.reconcile().await;
                tokio::task::yield_now().await;
            }
        });

        let c2 = Arc::clone(&coord);
        let s2 = Arc::clone(&store);
        let t_session = tokio::spawn(async move {
            for i in 0..80 {
                if i % 5 == 0 {
                    let _ = s2.mark_pending_disable(None);
                }
                let _ = c2.sync_session(signed_in("9042", true));
                c2.work_notifier().notify_one();
                tokio::task::yield_now().await;
            }
        });

        tokio::time::timeout(Duration::from_secs(30), async move {
            t_reconcile.await.unwrap();
            t_session.await.unwrap();
            let _ = shutdown_tx.send(());
            worker.await.unwrap();
        })
        .await
        .expect(
            "reconcile + sync_session + worker shutdown must finish within 30s without deadlock",
        );
    }

    #[tokio::test(flavor = "multi_thread", worker_threads = 2)]
    async fn unreadable_credentials_pauses_auto_register_preserves_ciphertext_and_replays_single_prior_switch_on_worker_unlock(
    ) {
        let dir = tempfile::tempdir().unwrap();
        let key = [0x5Au8; 32];
        let fail_open = Arc::new(AtomicBool::new(false));

        // Seed valid encrypted state on disk with an ACTIVE grant for "acct-A" AND "9050" opted out!
        {
            let seed_store = GhostPushStore::new(
                dir.path().to_path_buf(),
                Box::new(AesGcmCipher::from_key(key)),
            );
            let mut seed_state = StoredGhostPushState {
                status: StoredGrantStatus::Active,
                account_id: Some("acct-A".to_owned()),
                poll_token: Some(format!("bppp1.acctA{}", "X".repeat(38))),
                generation: Some("GEN_acct-A_GGGGGGGGGGG".to_owned()),
                registration_version: 1,
                registered_at_ms: 1_800_000_000_000,
                expires_at_ms: 1_800_000_000_000 + 30 * 86_400_000,
                poll_interval_seconds: 900,
                cursor: Some("p1.0.a".to_owned()),
                revoke_secret: Some("revoke-secret-acct-a-0123456789abcdef".to_owned()),
                ..Default::default()
            };
            seed_state.set_opted_out("9050", true);
            seed_store.save_state(&seed_state).unwrap();
        }
        let original_bytes = std::fs::read(dir.path().join("credentials.enc")).unwrap();

        // Boot with cipher temporarily failing `open` (e.g. locked Keychain).
        fail_open.store(true, Ordering::SeqCst);
        let store = Arc::new(GhostPushStore::new(
            dir.path().to_path_buf(),
            Box::new(ToggleableCipher {
                inner: AesGcmCipher::from_key(key),
                fail_open: Arc::clone(&fail_open),
            }),
        ));
        let transport = Arc::new(FakeTransport::new());
        let notifier = Arc::new(FakeNotifier::new());
        let coord = GhostPushCoordinator::new(
            Arc::clone(&store),
            transport.clone(),
            notifier.clone(),
            Arc::new(FakeLauncher::default()),
            Arc::new(|_| true),
            Arc::new(|| 1_800_000_000_000),
        )
        .unwrap();

        // Account B signs in ONCE while unreadable; `credentials.enc` stays byte-for-byte untouched!
        coord.sync_session(signed_in("acct-B", true));
        coord.reconcile().await;
        coord.poll_once().await;
        assert_eq!(transport.register_calls.lock().unwrap().len(), 0);
        assert_eq!(transport.poll_calls.lock().unwrap().len(), 0);
        assert_eq!(
            std::fs::read(dir.path().join("credentials.enc")).unwrap(),
            original_bytes
        );

        // Unlock cipher and drive ONLY background worker (`reconcile -> poll_once`) with ZERO new `sync_session`!
        // Must NOT poll `acct-A`; must revoke `acct-A` and activate `acct-B`!
        fail_open.store(false, Ordering::SeqCst);
        coord.reconcile().await;
        coord.poll_once().await;

        assert_eq!(transport.revoke_calls.lock().unwrap().len(), 1);
        assert_eq!(
            transport.revoke_calls.lock().unwrap()[0].1,
            "revoke-secret-acct-a-0123456789abcdef"
        );
        assert_eq!(transport.register_calls.lock().unwrap().len(), 1);
        assert_eq!(
            transport.register_calls.lock().unwrap()[0].claim.account_id,
            "acct-B"
        );
        {
            let poll_calls = transport.poll_calls.lock().unwrap();
            assert!(
                poll_calls.iter().all(|(tok, _)| !tok.contains("acctA")),
                "worker must never poll old account A after B was accepted while unreadable"
            );
        }
        assert!(store.load_state().unwrap().is_opted_out("9050"));

        // Sub-case B -> Unavailable -> background worker unlocks (no subsequent B heartbeat):
        // Re-seed Active A on disk, lock cipher, sync B once, then sync Unavailable while STILL locked,
        // then unlock and drive ONLY background `reconcile` + `poll_once`.
        // Must revoke A and emit 0 polls / 0 notifications for A!
        {
            let seed_store = GhostPushStore::new(
                dir.path().to_path_buf(),
                Box::new(AesGcmCipher::from_key(key)),
            );
            let mut seed_state = StoredGhostPushState {
                status: StoredGrantStatus::Active,
                account_id: Some("acct-A".to_owned()),
                poll_token: Some(format!("bppp1.acctA{}", "Y".repeat(38))),
                generation: Some("GEN_acct-A_YYYYYYYYYYY".to_owned()),
                registration_version: 1,
                registered_at_ms: 1_800_000_000_000,
                expires_at_ms: 1_800_000_000_000 + 30 * 86_400_000,
                poll_interval_seconds: 900,
                cursor: Some("p1.0.a2".to_owned()),
                revoke_secret: Some("revoke-secret-acct-a-subcase2-abcdef".to_owned()),
                ..Default::default()
            };
            seed_state.set_opted_out("9050", true);
            seed_store.save_state(&seed_state).unwrap();
        }
        fail_open.store(true, Ordering::SeqCst);
        let transport2 = Arc::new(FakeTransport::new());
        transport2.push_poll(PollInboxOutcome::Ok(PollInboxSuccess {
            latest: Some(PollInboxItem {
                id: "A".repeat(22),
                seq: 1,
                created_at_ms: 1_800_000_000_100,
                expires_at_ms: 1_800_000_900_000,
            }),
            next_cursor: "p1.1.a2".to_owned(),
            has_more: false,
        }));
        let notifier2 = Arc::new(FakeNotifier::new());
        let coord2 = GhostPushCoordinator::new(
            Arc::clone(&store),
            transport2.clone(),
            notifier2.clone(),
            Arc::new(FakeLauncher::default()),
            Arc::new(|_| true),
            Arc::new(|| 1_800_000_000_000),
        )
        .unwrap();

        coord2.sync_session(signed_in("acct-B", true));
        coord2.sync_session(DesktopSessionSnapshot {
            kind: SessionKind::Unavailable,
            account_id: None,
            game_token: None,
            auth_provider: String::new(),
            platform: None,
            flavor: None,
            upload_eligible: false,
            game_path: None,
            locale: None,
        });
        fail_open.store(false, Ordering::SeqCst);
        coord2.reconcile().await;
        coord2.poll_once().await;

        assert_eq!(transport2.revoke_calls.lock().unwrap().len(), 1);
        assert_eq!(
            transport2.revoke_calls.lock().unwrap()[0].1,
            "revoke-secret-acct-a-subcase2-abcdef"
        );
        assert_eq!(
            transport2.poll_calls.lock().unwrap().len(),
            0,
            "B -> Unavailable -> background unlock must NEVER poll old account A"
        );
        assert_eq!(notifier2.posted.lock().unwrap().len(), 0);

        // Sub-case B (locked) -> unlock -> Unavailable sync itself triggers recovery:
        // Must ALSO revoke A and emit 0 polls / 0 notifications for A!
        {
            let seed_store = GhostPushStore::new(
                dir.path().to_path_buf(),
                Box::new(AesGcmCipher::from_key(key)),
            );
            let seed_state = StoredGhostPushState {
                status: StoredGrantStatus::Active,
                account_id: Some("acct-A".to_owned()),
                poll_token: Some(format!("bppp1.acctA{}", "Z".repeat(38))),
                generation: Some("GEN_acct-A_ZZZZZZZZZZZ".to_owned()),
                registration_version: 1,
                registered_at_ms: 1_800_000_000_000,
                expires_at_ms: 1_800_000_000_000 + 30 * 86_400_000,
                poll_interval_seconds: 900,
                cursor: Some("p1.0.a3".to_owned()),
                revoke_secret: Some("revoke-secret-acct-a-subcase3-abcdef".to_owned()),
                ..Default::default()
            };
            seed_store.save_state(&seed_state).unwrap();
        }
        fail_open.store(true, Ordering::SeqCst);
        let transport3 = Arc::new(FakeTransport::new());
        transport3.push_poll(PollInboxOutcome::Ok(PollInboxSuccess {
            latest: Some(PollInboxItem {
                id: "C".repeat(22),
                seq: 1,
                created_at_ms: 1_800_000_000_100,
                expires_at_ms: 1_800_000_900_000,
            }),
            next_cursor: "p1.1.a3".to_owned(),
            has_more: false,
        }));
        let notifier3 = Arc::new(FakeNotifier::new());
        let coord3 = GhostPushCoordinator::new(
            Arc::clone(&store),
            transport3.clone(),
            notifier3.clone(),
            Arc::new(FakeLauncher::default()),
            Arc::new(|_| true),
            Arc::new(|| 1_800_000_000_000),
        )
        .unwrap();

        coord3.sync_session(signed_in("acct-B", true));
        fail_open.store(false, Ordering::SeqCst);
        coord3.sync_session(DesktopSessionSnapshot {
            kind: SessionKind::Unavailable,
            account_id: None,
            game_token: None,
            auth_provider: String::new(),
            platform: None,
            flavor: None,
            upload_eligible: false,
            game_path: None,
            locale: None,
        });
        coord3.reconcile().await;
        coord3.poll_once().await;

        assert_eq!(transport3.revoke_calls.lock().unwrap().len(), 1);
        assert_eq!(
            transport3.revoke_calls.lock().unwrap()[0].1,
            "revoke-secret-acct-a-subcase3-abcdef"
        );
        assert_eq!(
            transport3.poll_calls.lock().unwrap().len(),
            0,
            "B -> unlock via Unavailable sync must NEVER poll old account A"
        );
        assert_eq!(notifier3.posted.lock().unwrap().len(), 0);
    }

    #[tokio::test(flavor = "multi_thread", worker_threads = 2)]
    async fn late_account_a_disable_online_or_via_file_never_disturbs_account_b_desired_tap_or_active_grant(
    ) {
        let dir = tempfile::tempdir().unwrap();
        let store = Arc::new(GhostPushStore::new(
            dir.path().to_path_buf(),
            Box::new(AesGcmCipher::new_random().unwrap()),
        ));
        let entered = Arc::new(Notify::new());
        let release = Arc::new(Notify::new());
        let mut raw_transport = FakeTransport::new();
        raw_transport.block_register_notify = Some((Arc::clone(&entered), Arc::clone(&release)));
        raw_transport.ignore_cancel_in_register = AtomicBool::new(true);
        let transport = Arc::new(raw_transport);
        let notifier = Arc::new(FakeNotifier::new());
        let coord = GhostPushCoordinator::new(
            Arc::clone(&store),
            transport.clone(),
            notifier.clone(),
            Arc::new(FakeLauncher::default()),
            Arc::new(|_| true),
            Arc::new(|| 1_800_000_000_000),
        )
        .unwrap();

        // 1. Account A POST blocks in flight -> Account B syncs once (queued in `desired_register`)
        //    -> late online `set_enabled(false, Some("acct-A"))` arrives BEFORE A's POST finishes!
        //    B's `desired_register` MUST NOT be cleared!
        coord.sync_session(signed_in("acct-A", true));
        let coord_bg = Arc::clone(&coord);
        let task = tokio::spawn(async move {
            coord_bg.reconcile().await;
        });
        entered.notified().await;

        coord.sync_session(signed_in("acct-B", true));
        let (late_online_ok, _) = coord.set_enabled(false, false, Some("acct-A"));
        assert!(late_online_ok);

        // Release A's POST and then B's POST!
        release.notify_one();
        entered.notified().await;
        release.notify_one();
        task.await.unwrap();

        assert_eq!(coord.read_ui_state(Some("acct-B")), UI_STATE_ENABLED);
        assert!(store.load_state().unwrap().is_opted_out("acct-A"));
        assert_eq!(
            store.load_state().unwrap().account_id.as_deref(),
            Some("acct-B")
        );

        // 2. Give Account B a live clicked `tap.json`, then write an external file marker for Account A!
        //    Account B's active grant AND B's tap MUST remain untouched (both at runtime and on startup)!
        coord.handle_notification_click(GhostNotificationClick {
            locator: "B".repeat(22),
            account_id: "acct-B".to_owned(),
            expires_at_ms: 1_800_000_900_000,
        });
        assert!(coord.peek_tap().is_some());
        let revokes_before = transport.revoke_calls.lock().unwrap().len();

        store.mark_pending_disable(Some("acct-A")).unwrap();
        coord.poll_once().await;
        coord.reconcile().await;

        assert!(!store.has_pending_disable());
        assert_eq!(
            transport.revoke_calls.lock().unwrap().len(),
            revokes_before,
            "external disable marker for acct-A must NOT revoke acct-B"
        );
        assert_eq!(coord.read_ui_state(Some("acct-B")), UI_STATE_ENABLED);
        assert_eq!(
            coord.peek_tap().map(|t| t.account_id),
            Some("acct-B".to_owned())
        );

        // Startup path: write another external marker for acct-A and reboot coordinator!
        store.mark_pending_disable(Some("acct-A")).unwrap();
        let rebooted = GhostPushCoordinator::new(
            Arc::clone(&store),
            transport.clone(),
            notifier,
            Arc::new(FakeLauncher::default()),
            Arc::new(|_| true),
            Arc::new(|| 1_800_000_000_000),
        )
        .unwrap();
        assert!(!store.has_pending_disable());
        assert_eq!(rebooted.read_ui_state(Some("acct-B")), UI_STATE_ENABLED);
        assert_eq!(
            rebooted.peek_tap().map(|t| t.account_id),
            Some("acct-B".to_owned())
        );

        // Global sign-out marker (`None`) still revokes globally and clears tap!
        store.mark_pending_disable(None).unwrap();
        rebooted.reconcile().await;
        assert!(rebooted.peek_tap().is_none());
        assert_eq!(rebooted.read_ui_state(Some("acct-B")), UI_STATE_DISABLED);
        assert_eq!(
            transport.revoke_calls.lock().unwrap().len(),
            revokes_before + 1
        );
    }

    #[tokio::test(flavor = "multi_thread", worker_threads = 2)]
    async fn unreadable_disable_marker_is_retained_pauses_register_and_delivery_and_applies_opt_out_once_readable(
    ) {
        let dir = tempfile::tempdir().unwrap();
        let store = Arc::new(GhostPushStore::new(
            dir.path().to_path_buf(),
            Box::new(AesGcmCipher::new_random().unwrap()),
        ));
        store.mark_pending_disable(Some("acct-C")).unwrap();
        let marker_path = std::fs::read_dir(dir.path())
            .unwrap()
            .filter_map(Result::ok)
            .map(|e| e.path())
            .find(|p| {
                p.file_name()
                    .and_then(|n| n.to_str())
                    .is_some_and(|n| n.starts_with("disable-") && n.ends_with(".pending"))
            })
            .expect("disable marker must exist");

        // Temporarily deny reading the marker file (`chmod 0000` on Unix, `share_mode(0)` lock on Windows).
        #[cfg(unix)]
        {
            use std::os::unix::fs::PermissionsExt as _;
            std::fs::set_permissions(&marker_path, std::fs::Permissions::from_mode(0o000)).unwrap();
        }
        #[cfg(windows)]
        let _lock_guard = {
            use std::os::windows::fs::OpenOptionsExt as _;
            std::fs::OpenOptions::new()
                .read(true)
                .write(true)
                .share_mode(0)
                .open(&marker_path)
                .unwrap()
        };

        // Verify the read actually fails under this OS setup (skip permission-bit portion only if running as root on Unix).
        let read_currently_blocked = std::fs::read(&marker_path).is_err();
        let transport = Arc::new(FakeTransport::new());
        let coord = GhostPushCoordinator::new(
            Arc::clone(&store),
            transport.clone(),
            Arc::new(FakeNotifier::new()),
            Arc::new(FakeLauncher::default()),
            Arc::new(|_| true),
            Arc::new(|| 1_800_000_000_000),
        )
        .unwrap();

        if read_currently_blocked {
            assert!(
                marker_path.exists(),
                "unreadable disable marker must NEVER be unlinked before being read"
            );
            coord.sync_session(signed_in("acct-C", true));
            coord.reconcile().await;
            coord.poll_once().await;
            assert_eq!(transport.register_calls.lock().unwrap().len(), 0);
            assert!(marker_path.exists());
        }

        // Restore readability and confirm `"acct-C"` opt-out is absorbed, persisted, and never auto-registers!
        #[cfg(unix)]
        {
            use std::os::unix::fs::PermissionsExt as _;
            std::fs::set_permissions(&marker_path, std::fs::Permissions::from_mode(0o600)).unwrap();
        }
        #[cfg(windows)]
        drop(_lock_guard);

        coord.sync_session(signed_in("acct-C", true));
        coord.reconcile().await;
        assert!(!marker_path.exists());
        assert!(store.load_state().unwrap().is_opted_out("acct-C"));
        assert_eq!(transport.register_calls.lock().unwrap().len(), 0);

        // Directory-level enumeration error (`chmod 0300` on Unix): even when an active grant already
        // exists on disk (`acct-D`), inability to enumerate the marker directory MUST fail-closed and
        // pause polling/notifications until directory enumeration recovers!
        #[cfg(unix)]
        {
            use std::os::unix::fs::PermissionsExt as _;
            coord.sync_session(signed_in("acct-D", true));
            coord.reconcile().await;
            assert_eq!(coord.read_ui_state(Some("acct-D")), UI_STATE_ENABLED);

            store.mark_pending_disable(Some("acct-D")).unwrap();
            std::fs::set_permissions(dir.path(), std::fs::Permissions::from_mode(0o300)).unwrap();
            let dir_enum_blocked = std::fs::read_dir(dir.path()).is_err();
            if dir_enum_blocked {
                transport.push_poll(PollInboxOutcome::Ok(PollInboxSuccess {
                    latest: Some(PollInboxItem {
                        id: "D".repeat(22),
                        seq: 1,
                        created_at_ms: 1_800_000_000_100,
                        expires_at_ms: 1_800_000_900_000,
                    }),
                    next_cursor: "p1.1.d".to_owned(),
                    has_more: false,
                }));
                let polls_before = transport.poll_calls.lock().unwrap().len();
                coord.poll_once().await;
                assert_eq!(
                    transport.poll_calls.lock().unwrap().len(),
                    polls_before,
                    "directory enumeration error must pause polling instead of assuming 0 markers"
                );
            }
            std::fs::set_permissions(dir.path(), std::fs::Permissions::from_mode(0o700)).unwrap();
            coord.reconcile().await;
            assert!(!store.has_pending_disable());
            assert!(store.load_state().unwrap().is_opted_out("acct-D"));
        }
    }

    #[tokio::test(flavor = "multi_thread", worker_threads = 2)]
    async fn disable_during_blocking_permission_check_prevents_notification_post() {
        let dir = tempfile::tempdir().unwrap();
        let store = Arc::new(GhostPushStore::new(
            dir.path().to_path_buf(),
            Box::new(AesGcmCipher::new_random().unwrap()),
        ));
        let transport = Arc::new(FakeTransport::new());
        let notifier = Arc::new(FakeNotifier::new());
        let coord = GhostPushCoordinator::new(
            Arc::clone(&store),
            transport.clone(),
            notifier.clone(),
            Arc::new(FakeLauncher::default()),
            Arc::new(|_| true),
            Arc::new(|| 1_800_000_000_000),
        )
        .unwrap();

        coord.sync_session(signed_in("acct-P", true));
        coord.reconcile().await;
        assert_eq!(coord.read_ui_state(Some("acct-P")), UI_STATE_ENABLED);

        let perm_gate = BlockingGate::new();
        *notifier.block_permission_gate.lock().unwrap() = Some(Arc::clone(&perm_gate));
        transport.push_poll(PollInboxOutcome::Ok(PollInboxSuccess {
            latest: Some(PollInboxItem {
                id: "P".repeat(22),
                seq: 1,
                created_at_ms: 1_800_000_000_100,
                expires_at_ms: 1_800_000_900_000,
            }),
            next_cursor: "p1.1.afterp".to_owned(),
            has_more: false,
        }));

        let coord_poll = Arc::clone(&coord);
        let poll_task = tokio::spawn(async move {
            coord_poll.poll_once().await;
        });
        perm_gate.entered.notified().await;

        // Manual disable arrives while `permission_state()` is blocked!
        let (disabled_ok, _) = coord.set_enabled(false, false, Some("acct-P"));
        assert!(disabled_ok);
        perm_gate.release();
        poll_task.await.unwrap();
        coord.reconcile().await;

        assert_eq!(
            notifier.posted.lock().unwrap().len(),
            0,
            "must NOT post notification to OS if disabled while permission check was awaiting"
        );
    }

    #[tokio::test(flavor = "multi_thread", worker_threads = 2)]
    async fn daily_quota_persists_per_account_across_switches_and_renewal_obeys_backoff_without_starving_polls(
    ) {
        let dir = tempfile::tempdir().unwrap();
        let clock = Arc::new(AtomicI64::new(1_800_000_000_000));
        let clock_fn = {
            let clock = Arc::clone(&clock);
            Arc::new(move || clock.load(Ordering::SeqCst))
        };
        let store = Arc::new(GhostPushStore::new(
            dir.path().to_path_buf(),
            Box::new(AesGcmCipher::new_random().unwrap()),
        ));
        let transport = Arc::new(FakeTransport::new());
        let notifier = Arc::new(FakeNotifier::new());
        let coord = GhostPushCoordinator::new(
            Arc::clone(&store),
            transport.clone(),
            notifier.clone(),
            Arc::new(FakeLauncher::default()),
            Arc::new(|_| true),
            clock_fn,
        )
        .unwrap();

        coord.sync_session(signed_in("acct-A", true));
        coord.reconcile().await;
        for seq in 1..=3 {
            transport.push_poll(PollInboxOutcome::Ok(PollInboxSuccess {
                latest: Some(PollInboxItem {
                    id: format!("LOC_A_{seq:016}"),
                    seq,
                    created_at_ms: 1_800_000_000_100,
                    expires_at_ms: 1_800_000_900_000,
                }),
                next_cursor: format!("p1.{seq}.a"),
                has_more: false,
            }));
            coord.poll_once().await;
        }
        assert_eq!(notifier.posted.lock().unwrap().len(), 3);

        coord.sync_session(signed_in("acct-B", true));
        coord.reconcile().await;
        transport.push_poll(PollInboxOutcome::Ok(PollInboxSuccess {
            latest: Some(PollInboxItem {
                id: "LOC_B_0000000000000001".to_owned(),
                seq: 1,
                created_at_ms: 1_800_000_000_100,
                expires_at_ms: 1_800_000_900_000,
            }),
            next_cursor: "p1.1.b".to_owned(),
            has_more: false,
        }));
        coord.poll_once().await;
        assert_eq!(notifier.posted.lock().unwrap().len(), 4);

        coord.sync_session(signed_in("acct-A", true));
        coord.reconcile().await;
        transport.push_poll(PollInboxOutcome::Ok(PollInboxSuccess {
            latest: Some(PollInboxItem {
                id: "LOC_A_0000000000000004".to_owned(),
                seq: 4,
                created_at_ms: 1_800_000_000_100,
                expires_at_ms: 1_800_000_900_000,
            }),
            next_cursor: "p1.4.a".to_owned(),
            has_more: false,
        }));
        coord.poll_once().await;
        assert_eq!(
            notifier.posted.lock().unwrap().len(),
            4,
            "switching A -> B -> A on same UTC day must NOT reset A's 3/day quota"
        );

        let reg_count_before = transport.register_calls.lock().unwrap().len();
        transport.push_register(RegisterPollGrantOutcome::TransientError(
            "simulated 503".to_owned(),
        ));
        let t_renew = 1_800_000_000_000 + 8 * 86_400_000;
        clock.store(t_renew, Ordering::SeqCst);
        coord.sync_session(signed_in("acct-A", true));
        coord.reconcile().await;
        assert_eq!(
            transport.register_calls.lock().unwrap().len(),
            reg_count_before + 1
        );

        for offset_ms in [15_000, 30_000, 45_000] {
            clock.store(t_renew + offset_ms, Ordering::SeqCst);
            coord.sync_session(signed_in("acct-A", true));
            coord.reconcile().await;
        }
        assert_eq!(
            transport.register_calls.lock().unwrap().len(),
            reg_count_before + 1
        );
    }

    #[tokio::test(flavor = "multi_thread", worker_threads = 2)]
    async fn retained_click_callbacks_do_not_leak_coordinator_reference_cycle() {
        let dir = tempfile::tempdir().unwrap();
        let store = Arc::new(GhostPushStore::new(
            dir.path().to_path_buf(),
            Box::new(AesGcmCipher::new_random().unwrap()),
        ));
        let transport = Arc::new(FakeTransport::new());
        let notifier = Arc::new(FakeNotifier::new());
        let launcher = Arc::new(FakeLauncher::default());
        let coord = GhostPushCoordinator::new(
            store,
            transport.clone(),
            notifier.clone(),
            launcher.clone(),
            Arc::new(|_| true),
            Arc::new(|| 1_800_000_000_000),
        )
        .unwrap();

        coord.sync_session(signed_in("acct-cycle", true));
        coord.reconcile().await;
        transport.push_poll(PollInboxOutcome::Ok(PollInboxSuccess {
            latest: Some(PollInboxItem {
                id: "C".repeat(22),
                seq: 1,
                created_at_ms: 1_800_000_000_100,
                expires_at_ms: 1_800_000_900_000,
            }),
            next_cursor: "p1.1.cycle".to_owned(),
            has_more: false,
        }));
        coord.poll_once().await;

        let retained_cb = {
            let posted = notifier.posted.lock().unwrap();
            assert_eq!(posted.len(), 1);
            Arc::clone(&posted[0].1)
        };

        retained_cb(GhostNotificationClick {
            locator: "C".repeat(22),
            account_id: "acct-cycle".to_owned(),
            expires_at_ms: 1_800_000_900_000,
        });
        assert!(coord.peek_tap().is_some());
        assert_eq!(launcher.launched.lock().unwrap().len(), 1);

        let weak_coord = Arc::downgrade(&coord);
        let weak_notifier = Arc::downgrade(&notifier);
        drop(coord);
        drop(notifier);

        assert!(
            weak_coord.upgrade().is_none(),
            "retained notification callbacks must not keep GhostPushCoordinator alive"
        );
        assert!(
            weak_notifier.upgrade().is_none(),
            "dropping GhostPushCoordinator must release its retained notifier too"
        );

        retained_cb(GhostNotificationClick {
            locator: "C".repeat(22),
            account_id: "acct-cycle".to_owned(),
            expires_at_ms: 1_800_000_900_000,
        });
        assert_eq!(launcher.launched.lock().unwrap().len(), 1);
    }
}
