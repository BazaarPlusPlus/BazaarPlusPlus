import { useCardCatalog } from '@bazaarplusplus/ui/game';

import { getHeroColor } from '../../shared/lib/heroes';

/** The hero's portrait from the card catalog, or a dot in the hero's color. */
export function RunHeroMark({ heroKey }: { heroKey: string | null }) {
  const { heroIcon } = useCardCatalog();
  const portrait = heroIcon(heroKey, 'portrait');
  if (portrait) {
    return (
      <img
        src={portrait}
        alt=""
        aria-hidden="true"
        className="bpp-run-hero-portrait"
      />
    );
  }
  return (
    <span
      aria-hidden="true"
      className="size-3 shrink-0 rounded-bpp-pill"
      style={{ backgroundColor: getHeroColor(heroKey ?? '') }}
    />
  );
}
