import type { GameLocale } from './terms';

export type SocketEffectKind = 'musicNote' | 'attribute';

export type SocketEffectMeta = {
  kind: SocketEffectKind;
  musicNote?: string;
  attribute?: 'heated' | 'chilled';
  tag?: 'Weapon' | 'Burn' | 'Slow' | 'Shield' | 'Heal' | 'Haste' | 'Tempo';
  icon: string;
  title: string;
  badge: string;
  tooltip: string;
};

type LocalizedSocketEffect = Omit<
  SocketEffectMeta,
  'title' | 'badge' | 'tooltip'
> & {
  title: Record<GameLocale, string>;
  badge: Record<GameLocale, string>;
  tooltip: Record<GameLocale, string>;
};

const entries: Record<string, LocalizedSocketEffect> = {
  'a9adbfdc-567e-4fe6-a9e3-7eded0bc1279': {
    kind: 'musicNote',
    musicNote: 'A',
    tag: 'Weapon',
    icon: 'damage',
    title: { en: 'A Note (Weapon)', zh: '\u97f3\u7b26 A（\u6b66\u5668）' },
    badge: {
      en: 'Socket effect · Weapon',
      zh: '\u69fd\u4f4d\u6548\u679c · \u6b66\u5668'
    },
    tooltip: {
      en: 'The Weapon item here has its cooldown reduced by 10%',
      zh: '\u6b64\u5904\u7684\u6b66\u5668\u7269\u54c1\u51b7\u5374\u65f6\u95f4\u7f29\u77ed 10%'
    }
  },
  '9d043620-fcd5-40d7-94c0-208d31480562': {
    kind: 'musicNote',
    musicNote: 'B',
    tag: 'Burn',
    icon: 'burn',
    title: { en: 'B Note (Burn)', zh: '\u97f3\u7b26 B（\u707c\u70e7）' },
    badge: {
      en: 'Socket effect · Burn',
      zh: '\u69fd\u4f4d\u6548\u679c · \u707c\u70e7'
    },
    tooltip: {
      en: 'The Burn item here has its cooldown reduced by 10%',
      zh: '\u6b64\u5904\u7684\u707c\u70e7\u7269\u54c1\u51b7\u5374\u65f6\u95f4\u7f29\u77ed 10%'
    }
  },
  'c82b1942-e666-495e-8ed2-54ad13e15c97': {
    kind: 'musicNote',
    musicNote: 'C',
    tag: 'Slow',
    icon: 'slow',
    title: { en: 'C Note (Slow)', zh: '\u97f3\u7b26 C（\u51cf\u901f）' },
    badge: {
      en: 'Socket effect · Slow',
      zh: '\u69fd\u4f4d\u6548\u679c · \u51cf\u901f'
    },
    tooltip: {
      en: 'The Slow item here has its cooldown reduced by 10%',
      zh: '\u6b64\u5904\u7684\u51cf\u901f\u7269\u54c1\u51b7\u5374\u65f6\u95f4\u7f29\u77ed 10%'
    }
  },
  '38686c0c-ef93-4fb3-81ce-4f5f6d918f11': {
    kind: 'musicNote',
    musicNote: 'D',
    tag: 'Shield',
    icon: 'shield',
    title: { en: 'D Note (Shield)', zh: '\u97f3\u7b26 D（\u62a4\u76fe）' },
    badge: {
      en: 'Socket effect · Shield',
      zh: '\u69fd\u4f4d\u6548\u679c · \u62a4\u76fe'
    },
    tooltip: {
      en: 'The Shield item here has its cooldown reduced by 10%',
      zh: '\u6b64\u5904\u7684\u62a4\u76fe\u7269\u54c1\u51b7\u5374\u65f6\u95f4\u7f29\u77ed 10%'
    }
  },
  '001092a2-3703-4f7d-b686-ce812f6622ea': {
    kind: 'musicNote',
    musicNote: 'E',
    tag: 'Heal',
    icon: 'heal',
    title: {
      en: 'E Note (Heal or Regen)',
      zh: '\u97f3\u7b26 E（\u6cbb\u7597\u6216\u518d\u751f）'
    },
    badge: {
      en: 'Socket effect · Heal / Regen',
      zh: '\u69fd\u4f4d\u6548\u679c · \u6cbb\u7597 / \u518d\u751f'
    },
    tooltip: {
      en: 'The Heal or Regen item here has its cooldown reduced by 10%',
      zh: '\u6b64\u5904\u7684\u6cbb\u7597\u6216\u518d\u751f\u7269\u54c1\u51b7\u5374\u65f6\u95f4\u7f29\u77ed 10%'
    }
  },
  '04eca54a-69bf-4874-8b6d-56d284bb58be': {
    kind: 'musicNote',
    musicNote: 'F',
    tag: 'Haste',
    icon: 'haste',
    title: { en: 'F Note (Haste)', zh: '\u97f3\u7b26 F（\u52a0\u901f）' },
    badge: {
      en: 'Socket effect · Haste',
      zh: '\u69fd\u4f4d\u6548\u679c · \u52a0\u901f'
    },
    tooltip: {
      en: 'The Haste item here has its cooldown reduced by 10%',
      zh: '\u6b64\u5904\u7684\u52a0\u901f\u7269\u54c1\u51b7\u5374\u65f6\u95f4\u7f29\u77ed 10%'
    }
  },
  '681de13d-5388-4638-b2e7-20bc566fdda1': {
    kind: 'musicNote',
    musicNote: 'G',
    tag: 'Tempo',
    icon: 'tempo',
    title: { en: 'G Note (Tempo)', zh: '\u97f3\u7b26 G（\u8282\u594f）' },
    badge: {
      en: 'Socket effect · Tempo',
      zh: '\u69fd\u4f4d\u6548\u679c · \u8282\u594f'
    },
    tooltip: {
      en: 'The Tempo item here has its cooldown reduced by 10%',
      zh: '\u6b64\u5904\u7684\u8282\u594f\u7269\u54c1\u51b7\u5374\u65f6\u95f4\u7f29\u77ed 10%'
    }
  },
  'c017c0dd-af3c-47e0-b510-3661d9dcd7f2': {
    kind: 'attribute',
    attribute: 'heated',
    icon: 'burn',
    title: { en: 'Stove', zh: '\u7089\u7076' },
    badge: {
      en: 'Socket effect · Heated',
      zh: '\u69fd\u4f4d\u6548\u679c · \u52a0\u70ed'
    },
    tooltip: {
      en: 'The item here is Heated',
      zh: '\u6b64\u5904\u7684\u7269\u54c1\u5904\u4e8e\u52a0\u70ed\u72b6\u6001'
    }
  },
  'd5515ae3-b98d-4272-8add-82f441969ffe': {
    kind: 'attribute',
    attribute: 'chilled',
    icon: 'freeze',
    title: { en: 'Cooler', zh: '\u51b7\u5374\u5668' },
    badge: {
      en: 'Socket effect · Chilled',
      zh: '\u69fd\u4f4d\u6548\u679c · \u51b0\u51bb'
    },
    tooltip: {
      en: 'The item here is Chilled',
      zh: '\u6b64\u5904\u7684\u7269\u54c1\u5904\u4e8e\u51b0\u51bb\u72b6\u6001'
    }
  }
};

export function socketEffectMeta(
  templateId: string | null | undefined,
  locale: GameLocale
): SocketEffectMeta | undefined {
  if (!templateId) return undefined;
  const entry = entries[templateId.toLowerCase()];
  if (!entry) return undefined;
  return {
    ...entry,
    title: entry.title[locale],
    badge: entry.badge[locale],
    tooltip: entry.tooltip[locale]
  };
}

export function isSocketEffectTemplate(templateId: string | null | undefined) {
  return !!templateId && templateId.toLowerCase() in entries;
}

export const knownSocketEffectIds = Object.keys(entries);
