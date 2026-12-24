import type { CardFrameMode, GameLocale } from '@bazaarplusplus/ui/game';

export type OverlayOptions = {
  view: 'all' | 'stash' | 'days';
  lang: GameLocale;
  fx: '0' | '1';
  frame: CardFrameMode;
};

export function readOptions(search: string): OverlayOptions {
  const params = new URLSearchParams(search);
  const view = params.get('view');
  return {
    view: view === 'stash' || view === 'days' ? view : 'all',
    lang: params.get('lang') === 'en' ? 'en' : 'zh',
    fx: params.get('fx') === '0' ? '0' : '1',
    frame: params.get('frame') === 'css' ? 'css' : 'auto'
  };
}

export type OverlaySettings = Omit<OverlayOptions, 'frame'>;

export function overlayV2Url(
  overlayUrl: string,
  { view, lang, fx }: OverlaySettings
) {
  const url = new URL('/overlay/v2', overlayUrl);
  url.search = new URLSearchParams({ view, lang, fx }).toString();
  return url.href;
}
