import { lazy, Suspense, useEffect, useState, type ComponentType } from 'react';
import { createRoot } from 'react-dom/client';
import { Button, StatusPanel } from '@bazaarplusplus/ui';
import { CardCatalog, gameTerms } from '@bazaarplusplus/ui/game';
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
const catalogSource = { base: '/card-art/' };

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
      <header className="docs-header flex items-center gap-3 border-b border-line bg-sidebar px-6">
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
            ' md:grid docs-nav content-start border-line md:border-r p-4 bg-sidebar'
          }
        >
          {nav(pages)}
        </nav>
        <main className="min-w-0 p-4 md:p-8 grid content-start gap-6">
          <h1 className="text-display font-semibold">{name}</h1>
          {slug === 'overview' ? (
            <>
              {[
                [t('基础', 'Foundations'), pages.slice(1, 2)],
                [t('界面组件', 'Interface components'), pages.slice(2, 10)],
                [t('游戏组件', 'Game components'), pages.slice(10)]
              ].map(([label, entries]) => (
                <section key={String(label)}>
                  <h2 className="text-title mb-2">{String(label)}</h2>
                  <div className="index-grid">
                    {nav(entries as (typeof pages)[number][])}
                  </div>
                </section>
              ))}
              <section className="min-w-0 rounded-panel border border-line bg-panel p-4 grid gap-3">
                <h2 className="text-title">
                  {t(
                    '外部项目安装（GitHub Packages）',
                    'Install (@bazaarplusplus/ui)'
                  )}
                </h2>
                <p className="text-body text-text-2">
                  {t(
                    '通过 GitHub Packages 安装需在 .npmrc 配置 @bazaarplusplus 仓库与具备 read:packages 权限的 Token，并引入 React 19。',
                    'GitHub Packages requires a .npmrc registry entry and a token with read:packages scope, plus React 19.'
                  )}
                </p>
                <pre className="overflow-x-auto p-3 bg-canvas rounded-control text-code">{`# .npmrc
@bazaarplusplus:registry=https://npm.pkg.github.com
//npm.pkg.github.com/:_authToken=\${GITHUB_TOKEN}

# Install
bun add @bazaarplusplus/ui react@^19 react-dom@^19`}</pre>
                <pre className="overflow-x-auto p-3 bg-canvas rounded-control text-code">{`/* Tailwind CSS v4 */
@import 'tailwindcss';
@import '@bazaarplusplus/ui/tokens.css';
@import '@bazaarplusplus/ui/theme.css';
@import '@bazaarplusplus/ui/styles.css';

/* Components */
import { Button, Badge } from '@bazaarplusplus/ui';
import { CardCatalog, CardTile } from '@bazaarplusplus/ui/game';`}</pre>
              </section>
              <a
                className="text-text-2 underline"
                href={
                  'https://github.com/BazaarPlusPlus/BazaarPlusPlus/blob/master/' +
                  t('docs/design.md', 'design/README.md')
                }
              >
                {t('视觉规范', 'Design guidelines')}
              </a>
              {lang === 'en' && (
                <div className="flex gap-4 text-text-2 underline">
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
              <section className="min-w-0 rounded-panel border border-line bg-panel p-4">
                <CardCatalog source={catalogSource} locale={lang}>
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
                <pre className="overflow-x-auto p-4 bg-panel rounded-panel text-code">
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
