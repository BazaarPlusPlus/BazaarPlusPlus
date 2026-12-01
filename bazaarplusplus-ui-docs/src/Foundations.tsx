import tokens from '../../design/tokens.json';
import { type DemoProps, translate } from './copy';

type FoundationEntry = {
  cssVar: string;
  utility?: string;
  value: string;
  swatch?: string;
};

function tailwindColorUtility(name: string): string {
  const tw = name.startsWith('bg-') ? name.slice('bg-'.length) : name;
  if (name.startsWith('bg-')) return `bg-bpp-${tw}`;
  if (name.startsWith('line')) return `border-bpp-${tw}`;
  if (name.startsWith('text-')) return `text-bpp-${tw}`;
  return `*-bpp-${tw}`;
}

function formatTokenValue(raw: string): string {
  const alias = /^\{([A-Za-z0-9][A-Za-z0-9_.-]*)\}$/.exec(raw);
  return alias ? `var(--bpp-${alias[1]})` : raw;
}

export default function Foundations({ lang }: DemoProps) {
  const t = (zh: string, en: string) => translate(lang, zh, en);
  const groups: readonly (readonly [string, readonly FoundationEntry[]])[] = [
    [
      t('颜色', 'Colour'),
      tokens.color.tokens
        .filter(
          (c) => !c.name.startsWith('ingame-') && !c.name.startsWith('card-')
        )
        .map((c) => {
          const cssVar = `--bpp-${c.name}`;
          return {
            cssVar,
            utility: tailwindColorUtility(c.name),
            value: formatTokenValue(c.value.dark),
            swatch: `var(${cssVar})`
          };
        })
    ],
    [
      t('间距', 'Spacing'),
      tokens.spacing.tokens.map((s) => ({
        cssVar: `--bpp-${s.name}`,
        value: s.value
      }))
    ],
    [
      t('圆角', 'Radius'),
      tokens.radius.tokens.map((r) => ({
        cssVar: `--bpp-${r.name}`,
        utility: `rounded-bpp-${r.name.slice('r-'.length)}`,
        value: r.value
      }))
    ],
    [
      t('字体与字号', 'Type'),
      [
        {
          cssVar: '--bpp-font-ui',
          utility: 'font-bpp-sans',
          value: 'sans-serif'
        },
        {
          cssVar: '--bpp-font-mono',
          utility: 'font-bpp-mono',
          value: 'monospace'
        },
        ...tokens.type.groups.flatMap((g) =>
          g.styles.map((s) => ({
            cssVar: `--bpp-type-${s.name}`,
            utility: `text-bpp-${s.name}`,
            value: s.fontSize
          }))
        )
      ]
    ],
    [
      t('动效', 'Motion'),
      tokens.motion.tokens.map((m) => ({
        cssVar: `--bpp-${m.name}`,
        value: m.value
      }))
    ]
  ];
  return groups.map(([title, entries]) => (
    <section key={title}>
      <h2 className="text-bpp-title mb-3">{title}</h2>
      <dl className="grid sm:grid-cols-2 gap-x-6">
        {entries.map((e) => (
          <div
            key={e.cssVar}
            className="flex flex-wrap items-center gap-x-2 gap-y-0.5 border-t border-bpp-line py-2 text-bpp-code font-bpp-mono"
          >
            <div className="flex min-w-0 items-center gap-2">
              {e.swatch && (
                <span
                  className="size-4 shrink-0 rounded-bpp-inner border border-bpp-line"
                  style={{ background: e.swatch }}
                />
              )}
              <dt className="min-w-0 break-all">
                {e.cssVar}
                {e.utility && (
                  <span className="ml-2 text-bpp-code-small text-bpp-text-3">
                    {e.utility}
                  </span>
                )}
              </dt>
            </div>
            <dd className="ml-auto shrink-0 text-bpp-text-2">{e.value}</dd>
          </div>
        ))}
      </dl>
    </section>
  ));
}
