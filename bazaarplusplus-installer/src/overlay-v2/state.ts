import type { CardSize } from '@bazaarplusplus/ui/game';
import { useEffect, useState } from 'react';

export type StashCard = {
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

export type OverlayState = {
  mode: 'live' | 'recent' | 'idle';
  run: Run | null;
  battles: Battle[];
  stash_available: boolean;
  stash_cards: StashCard[];
  unlocked_stash_sockets_mask: number | null;
  catalog_revision: string | null;
};

export function useOverlayState() {
  const [state, setState] = useState<OverlayState | null>(null);
  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    let tag: string | null = null;
    let pending = false;
    async function poll() {
      if (pending) return;
      pending = true;
      try {
        const response = await fetch('/api/overlay/v2/state', {
          signal,
          headers: tag ? { 'If-None-Match': tag } : {}
        });
        if (response.status === 304 || !response.ok) return;
        const next: OverlayState = await response.json();
        if (signal.aborted) return;
        tag = response.headers.get('ETag');
        setState(next);
      } catch {
        // Keep the last frame while the local stream service restarts.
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
  return state;
}
