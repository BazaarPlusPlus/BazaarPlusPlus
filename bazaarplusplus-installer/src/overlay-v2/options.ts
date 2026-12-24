import type { CardFrameMode, GameLocale } from '@bazaarplusplus/ui/game';

export type OverlayOptions = {
  lang: GameLocale;
  frame: CardFrameMode;
};

export function readOptions(search: string): OverlayOptions {
  const params = new URLSearchParams(search);
  return {
    lang: params.get('lang') === 'en' ? 'en' : 'zh',
    frame: params.get('frame') === 'css' ? 'css' : 'auto'
  };
}

export type OverlayV2UrlOptions = {
  lang?: GameLocale;
};

export function overlayV2Url(
  overlayUrl: string,
  options?: OverlayV2UrlOptions
) {
  const url = new URL('/overlay/v2', overlayUrl);
  if (options?.lang === 'en') {
    url.searchParams.set('lang', 'en');
  }
  return url.href;
}
