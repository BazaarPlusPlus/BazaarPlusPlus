import type { ReactNode } from 'react';
import {
  HeroBadge as GameHeroBadge,
  type HeroIconVariant
} from '@bazaarplusplus/ui/game';

import type { Locale } from '../../app/router';
import { getHeroDisplayName } from '../../content/site-copy';
import { getHeroColor } from '../lib/heroes';

type HeroBadgeProps = {
  hero: string;
  heroKey?: string;
  locale?: Locale;
  selected?: boolean;
  variant?: HeroIconVariant;
  children?: ReactNode;
};

export default function HeroBadge({
  hero,
  heroKey,
  locale,
  selected = false,
  variant,
  children
}: HeroBadgeProps) {
  return (
    <GameHeroBadge
      name={locale ? getHeroDisplayName(hero, locale) : hero}
      heroKey={heroKey ?? hero}
      color={getHeroColor(hero)}
      variant={variant}
      selected={selected}
    >
      {children}
    </GameHeroBadge>
  );
}
