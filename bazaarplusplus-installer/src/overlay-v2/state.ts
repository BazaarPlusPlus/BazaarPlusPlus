import type { CardSize } from '@bazaarplusplus/ui/game';
import { useEffect, useState } from 'react';
import type {
  StreamOverlayDisplayMode,
  StreamOverlayVersion
} from '../types/backend';

export type OverlayCard = {
  instance_id: string;
  template_id: string;
  name: string | null;
  name_zh: string | null;
  size: CardSize;
  slot: number;
  tier: string | null;
  enchant: string | null;
  attributes: Record<string, number>;
};

export type StashCard = OverlayCard;

export type Battle = {
  battle_id: string;
  day: number | null;
  result: 'win' | 'loss';
  opponent_hero: string | null;
};

export type Run = {
  hero: string | null;
  day: number | null;
  victories: number | null;
  losses: number | null;
  prestige: number | null;
  player_rating: number | null;
};

export type HistoryRun = {
  run_id: string;
  hero: string;
  victories: number | null;
  losses: number | null;
  prestige: number | null;
  battle_count: number | null;
  board_cards: OverlayCard[];
  strip_url: string | null;
};

export type EffectiveOverlaySettings = {
  overlay_version: StreamOverlayVersion;
  display_mode: StreamOverlayDisplayMode;
  show_stash: boolean;
  show_days: boolean;
  show_history: boolean;
};

export const defaultEffectiveSettings: EffectiveOverlaySettings = {
  overlay_version: 'v2',
  display_mode: 'current',
  show_stash: true,
  show_days: true,
  show_history: true
};

export type OverlayState = {
  mode: 'live' | 'recent' | 'idle';
  settings?: Partial<EffectiveOverlaySettings>;
  run: Run | null;
  battles: Battle[];
  stash_available: boolean;
  stash_cards: OverlayCard[];
  unlocked_stash_sockets_mask: number | null;
  history_runs?: HistoryRun[];
  catalog_revision: string | null;
};

export function resolveSettings(
  settings?: Partial<EffectiveOverlaySettings>
): EffectiveOverlaySettings {
  return {
    overlay_version: settings?.overlay_version === 'v1' ? 'v1' : 'v2',
    display_mode:
      settings?.display_mode === 'hero' || settings?.display_mode === 'herohalf'
        ? settings.display_mode
        : 'current',
    show_stash: settings?.show_stash ?? true,
    show_days: settings?.show_days ?? true,
    show_history: settings?.show_history ?? true
  };
}

export function reconcileHistory(
  previous: OverlayState | null,
  next: OverlayState
) {
  if (!previous?.history_runs?.length || !next.history_runs?.length)
    return next;
  const runs = previous.history_runs;
  const byId = new Map(runs.map((run) => [run.run_id, run]));
  // The backend serializes fields and card attributes in a stable order.
  const history_runs = next.history_runs.map((run) => {
    const old = byId.get(run.run_id);
    return old && JSON.stringify(old) === JSON.stringify(run) ? old : run;
  });
  const unchanged =
    history_runs.length === runs.length &&
    history_runs.every((run, index) => run === runs[index]);
  return { ...next, history_runs: unchanged ? runs : history_runs };
}

export function useOverlayState() {
  const [state, setState] = useState<OverlayState | null>(null);
  const [stale, setStale] = useState(false);
  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    let tag: string | null = null;
    let pending = false;
    let consecutiveFailures = 0;
    async function poll() {
      if (pending) return;
      pending = true;
      try {
        const response = await fetch('/api/overlay/v2/state', {
          signal,
          headers: tag ? { 'If-None-Match': tag } : {}
        });
        if (response.status === 304) {
          consecutiveFailures = 0;
          if (!signal.aborted) setStale(false);
          return;
        }
        if (!response.ok) {
          consecutiveFailures += 1;
          if (!signal.aborted && consecutiveFailures >= 3) setStale(true);
          return;
        }
        const next: OverlayState = await response.json();
        if (signal.aborted) return;
        consecutiveFailures = 0;
        tag = response.headers.get('ETag');
        setStale(false);
        setState((previous) => reconcileHistory(previous, next));
      } catch {
        // Keep the last frame while the local stream service restarts.
        consecutiveFailures += 1;
        if (!signal.aborted && consecutiveFailures >= 3) setStale(true);
      } finally {
        pending = false;
      }
    }
    void poll();
    const interval = window.setInterval(() => void poll(), 350);
    return () => {
      window.clearInterval(interval);
      controller.abort();
    };
  }, []);
  return { state, stale };
}
