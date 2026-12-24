import { useMemo } from 'react';
import { CardCatalog, publishedCardSource } from '@bazaarplusplus/ui/game';
import { LiveStashBoard } from './LiveStashBoard';
import { RunDayStrip } from './RunDayStrip';
import type { OverlayOptions } from './options';
import { useOverlayState } from './state';

export function OverlayV2App({ options }: { options: OverlayOptions }) {
  const { view, lang } = options;
  const state = useOverlayState();
  const revision = state?.catalog_revision;
  const source = useMemo(
    () =>
      revision ? { base: '/card-catalog', revision } : publishedCardSource,
    [revision]
  );
  const hasDays =
    (state?.battles.length ?? 0) > 0 ||
    (state?.mode === 'live' && state.run?.day != null);
  if (
    !state?.run ||
    state.mode === 'idle' ||
    (view === 'stash' && state.mode === 'recent') ||
    (view === 'days' && !hasDays)
  ) {
    return (
      <div className="glass notice">
        {lang === 'zh' ? '等待对局开始…' : 'Waiting for match…'}
      </div>
    );
  }
  return (
    <CardCatalog source={source} locale={lang} preloadLocaleText={false}>
      <main className="overlay">
        {view !== 'stash' && (
          <RunDayStrip
            run={state.run}
            battles={state.battles}
            live={state.mode === 'live'}
          />
        )}
        {view !== 'days' && state.mode === 'live' && (
          <LiveStashBoard state={state} options={options} />
        )}
      </main>
    </CardCatalog>
  );
}
