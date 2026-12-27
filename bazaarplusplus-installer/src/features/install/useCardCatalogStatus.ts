import { useCallback, useEffect, useState } from 'react';
import { commandClient } from '../../api/commandClient';
import type { CardCatalogStatus } from '../../types/backend';
import {
  observeWindowHidden,
  observeWindowResume
} from '../shared/windowActivity';

const EXPORT_POLL_MS = 1000;

export function useCardCatalogStatus() {
  const [status, setStatus] = useState<CardCatalogStatus | null>(null);
  const [rebuilds, setRebuilds] = useState(0);
  useEffect(() => {
    let hidden = document.visibilityState === 'hidden';
    let request = 0;
    let timer: ReturnType<typeof setTimeout> | undefined;
    const poll = async (rebuild: boolean) => {
      const current = ++request;
      clearTimeout(timer);
      try {
        const next = await (rebuild
          ? commandClient.rebuildCardCatalog()
          : commandClient.getCardCatalog());
        if (current !== request) return;
        setStatus(next);
        if (!hidden && next.progress)
          timer = setTimeout(() => void poll(false), EXPORT_POLL_MS);
      } catch {}
    };
    const stopHidden = observeWindowHidden(() => {
      hidden = true;
      clearTimeout(timer);
    });
    const stopResume = observeWindowResume(() => {
      hidden = false;
      void poll(false);
    });
    void poll(rebuilds > 0);
    return () => {
      request++;
      stopHidden();
      stopResume();
      clearTimeout(timer);
    };
  }, [rebuilds]);
  const rebuild = useCallback(() => setRebuilds((n) => n + 1), []);
  return { status, rebuild };
}
