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
