import { lazy, Suspense, useEffect, useState, type ComponentType } from 'react';
import { createRoot } from 'react-dom/client';
import { Button, StatusPanel } from '@bazaarplusplus/ui';
import { CardCatalog, gameTerms } from '@bazaarplusplus/ui/game';
import { cardSource } from './cards';
import { pages } from './pages';
import { translate, type Locale, type DemoProps } from './copy';
import Foundations from './Foundations';
import mark from '../../design/assets/Logos/bpp-mark.svg';
import './styles/global.css';
const demos = import.meta.glob<{ default: ComponentType<DemoProps> }>(
  ['./demos/*.tsx', '!./demos/run-replay.tsx'],
  { eager: true }
);
const sources = import.meta.glob<string>('./demos/*.tsx', {
  eager: true,
  query: '?raw',
  import: 'default'
});
const slug = location.pathname.replace(/^\/+|\/+$/g, '') || 'overview';
const Replay = lazy(() => import('./demos/run-replay'));
const demoPath = './demos/' + slug + '.tsx';
const Demo = slug === 'run-replay' ? Replay : demos[demoPath]?.default;

function App() {
  const [lang, setLang] = useState<Locale>(
    new URLSearchParams(location.search).get('lang') === 'en' ? 'en' : 'zh'
  );
  const t = (zh: string, en: string) => translate(lang, zh, en);
  const [menu, setMenu] = useState(false);
  const page = pages.find(([key]) => key === slug);
  const name = page ? t(page[1], page[2]) : t('页面不存在', 'Page not found');
  useEffect(() => {
    document.title = name + ' · BazaarPlusPlus';
    document.documentElement.lang = lang === 'zh' ? 'zh-CN' : 'en';
  }, [name, lang]);
  const href = (key: string) =>
    (key === 'overview' ? '/' : '/' + key) + (lang === 'en' ? '?lang=en' : '');
  const nav = (entries: readonly (typeof pages)[number][]) =>
    entries.map(([key, zh, en]) => (
      <a
        className="nav-link"
        aria-current={key === slug ? 'page' : undefined}
        key={key}
        href={href(key)}
      >
        {t(zh, en)}
      </a>
    ));
  return (
    <>
      <header className="docs-header flex items-center gap-3 border-b border-bpp-line bg-bpp-sidebar px-6">
        <a
          className="flex items-center gap-2 font-semibold"
          href={href('overview')}
        >
          <img src={mark} width="28" height="28" alt="" />
          BazaarPlusPlus
        </a>
        <span className="ml-auto md:hidden">
          <Button size="sm" onClick={() => setMenu(!menu)} aria-expanded={menu}>
            {t('目录', 'Contents')}
          </Button>
        </span>
        <span className="md:ml-auto">
          <Button
            variant="ghost"
            size="sm"
            onClick={() => {
              const next = lang === 'zh' ? 'en' : 'zh';
              history.replaceState(
                null,
                '',
                location.pathname + (next === 'en' ? '?lang=en' : '')
              );
              setLang(next);
            }}
          >
            {t('English', '中文')}
          </Button>
        </span>
      </header>
      <div className="layout">
        <nav
          aria-label={t('组件目录', 'Component directory')}
          className={
            (menu ? 'grid' : 'hidden') +
            ' md:grid docs-nav content-start border-bpp-line md:border-r p-4 bg-bpp-sidebar'
          }
        >
          {nav(pages)}
        </nav>
        <main className="min-w-0 p-4 md:p-8 grid content-start gap-6">
          <h1 className="text-bpp-display font-semibold">{name}</h1>
          {slug === 'overview' ? (
            <>
              {[
                [t('基础', 'Foundations'), pages.slice(1, 2)],
                [t('界面组件', 'Interface components'), pages.slice(2, 11)],
                [t('游戏组件', 'Game components'), pages.slice(11)]
              ].map(([label, entries]) => (
                <section key={String(label)}>
                  <h2 className="text-bpp-title mb-2">{String(label)}</h2>
                  <div className="index-grid">
                    {nav(entries as (typeof pages)[number][])}
                  </div>
                </section>
              ))}
              <section className="min-w-0 rounded-bpp-panel border border-bpp-line bg-bpp-panel p-4 grid gap-3">
                <h2 className="text-bpp-title">
                  {t(
                    '快速开始（@bazaarplusplus/ui）',
                    'Quick start (@bazaarplusplus/ui)'
                  )}
                </h2>
                <p className="text-bpp-body text-bpp-text-2">
                  {t(
                    '从 npm 安装 @bazaarplusplus/ui 并引入 React 19。@bazaarplusplus/ui/theme.css 采用增量式注册，提供 bg-bpp-*、text-bpp-*、border-bpp-*、rounded-bpp-*、font-bpp-sans、font-bpp-mono 与字号工具类，不会覆盖 Tailwind 默认色板与字体栈。',
                    'Install @bazaarplusplus/ui from npm alongside React 19. @bazaarplusplus/ui/theme.css is additive: it registers bpp-* Tailwind utilities reading --bpp-* tokens without resetting Tailwind default colors or font scales.'
                  )}
                </p>
                <pre className="overflow-x-auto p-3 bg-bpp-canvas rounded-bpp-control text-bpp-code font-bpp-mono">{`# Install
bun add @bazaarplusplus/ui react@^19 react-dom@^19
# or: npm install @bazaarplusplus/ui react@^19 react-dom@^19`}</pre>
                <pre className="overflow-x-auto p-3 bg-bpp-canvas rounded-bpp-control text-bpp-code font-bpp-mono">{`/* Tailwind CSS v4 — additive bpp-* theme utilities */
@import 'tailwindcss';
@import '@bazaarplusplus/ui/tokens.css';
@import '@bazaarplusplus/ui/theme.css';
@import '@bazaarplusplus/ui/styles.css';

/* Components */
import { Button, Field, FilterPill, Input, Select } from '@bazaarplusplus/ui';
import { CardCatalog, CardTile } from '@bazaarplusplus/ui/game';

/* Additive Tailwind utilities (Tailwind defaults stay intact) */
<div className="bg-bpp-panel text-bpp-text-1 rounded-bpp-panel border border-bpp-line p-4" />`}</pre>
              </section>
              <a
                className="text-bpp-text-2 underline"
                href={
                  'https://github.com/BazaarPlusPlus/BazaarPlusPlus/blob/master/' +
                  t('docs/design.md', 'design/README.md')
                }
              >
                {t('视觉规范', 'Design guidelines')}
              </a>
              {lang === 'en' && (
                <div className="flex gap-4 text-bpp-text-2 underline">
                  <a href="https://github.com/BazaarPlusPlus/BazaarPlusPlus/blob/master/design/writing.md">
                    Writing guidelines
                  </a>
                  <a href="https://github.com/BazaarPlusPlus/BazaarPlusPlus/tree/master/design/components">
                    Component guidelines
                  </a>
                </div>
              )}
            </>
          ) : slug === 'foundations' ? (
            <Foundations lang={lang} />
          ) : Demo ? (
            <>
              <section className="min-w-0 rounded-bpp-panel border border-bpp-line bg-bpp-panel p-4">
                <CardCatalog source={cardSource} locale={lang}>
                  <Suspense
                    fallback={
                      <StatusPanel
                        kind="loading"
                        compact
                        title={gameTerms[lang].loading}
                      />
                    }
                  >
                    <Demo lang={lang} />
                  </Suspense>
                </CardCatalog>
              </section>
              <details>
                <summary>{t('示例源码', 'Example source')}</summary>
                <pre className="overflow-x-auto p-4 bg-bpp-panel rounded-bpp-panel text-bpp-code font-bpp-mono">
                  {sources[demoPath]}
                </pre>
              </details>
            </>
          ) : (
            <a href={href('overview')}>{t('返回概览', 'Back to overview')}</a>
          )}
        </main>
      </div>
    </>
  );
}
createRoot(document.getElementById('root')!).render(<App />);
