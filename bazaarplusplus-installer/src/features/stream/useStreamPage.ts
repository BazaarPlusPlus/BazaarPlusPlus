import { useEffect, useMemo, useRef, useSyncExternalStore } from 'react';
import { openUrl } from '@tauri-apps/plugin-opener';
import { commandClient } from '../../api/commandClient';
import { hasTauriRuntime } from '../../api/runtime';
import { useI18n } from '../../i18n/LocaleProvider';
import {
  awaitMainWindowBootState,
  observeWindowHidden,
  observeWindowResume
} from '../shared/windowActivity';
import {
  createStreamWorkflow,
  type StreamClipboard,
  type StreamOpener,
  type StreamScheduler
} from './streamWorkflow';

const browserScheduler: StreamScheduler = {
  setInterval: (callback, delayMs) => window.setInterval(callback, delayMs),
  clearInterval: (handle) => window.clearInterval(handle as number),
  setTimeout: (callback, delayMs) => window.setTimeout(callback, delayMs),
  clearTimeout: (handle) => window.clearTimeout(handle as number)
};

const browserClipboard: StreamClipboard = {
  writeText: (value) => navigator.clipboard.writeText(value)
};

const streamOpener: StreamOpener = {
  async open(url) {
    if (hasTauriRuntime()) {
      await openUrl(url);
      return;
    }

    window.open(url, '_blank', 'noopener,noreferrer');
  }
};

export function useStreamPage() {
  // The workflow is created once, so the locale enters as a live read rather
  // than a captured value.
  const { locale } = useI18n();
  const localeRef = useRef(locale);
  localeRef.current = locale;

  const workflow = useMemo(
    () =>
      createStreamWorkflow({
        commands: commandClient,
        scheduler: browserScheduler,
        clipboard: browserClipboard,
        opener: streamOpener,
        currentLocale: () => localeRef.current
      }),
    []
  );
  const snapshot = useSyncExternalStore(
    workflow.subscribe,
    workflow.getSnapshot,
    workflow.getSnapshot
  );

  useEffect(() => {
    let active = true;
    if (hasTauriRuntime()) {
      void awaitMainWindowBootState().then((boot) => {
        if (!active) return;
        // Fail safe to read-only status when boot state is unknown so an
        // unavailable registration never restarts a tray-stopped service.
        void workflow.start({
          ensureOnStart: boot !== null && !boot.streamReadOnlyOnMount
        });
      });
    } else {
      void workflow.start({ ensureOnStart: true });
    }
    // A window hidden to the tray keeps this page mounted; polling stops
    // until the window comes back.
    const stopObservingHidden = observeWindowHidden(() => workflow.pause());
    const stopObservingResume = observeWindowResume(() => workflow.resume());
    return () => {
      active = false;
      stopObservingHidden();
      stopObservingResume();
      workflow.dispose();
    };
  }, [workflow]);

  return { snapshot, intents: workflow.intents };
}
