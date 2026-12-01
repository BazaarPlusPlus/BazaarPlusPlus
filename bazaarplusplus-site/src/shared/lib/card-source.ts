import { publishedCardSource, type CardSource } from '@bazaarplusplus/ui/game';

function resolveSiteCardSource(): CardSource {
  const customBase = (import.meta.env as Record<string, string | undefined>)
    .VITE_CARD_CATALOG_BASE;
  return customBase ? { base: customBase } : publishedCardSource;
}

export const siteCardSource: CardSource = resolveSiteCardSource();
