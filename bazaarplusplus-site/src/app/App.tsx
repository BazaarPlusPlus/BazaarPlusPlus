import { lazy, Suspense, useEffect, useMemo, useState } from 'react';

import { getPageTitle } from '../content/site-copy';
import DownloadPage from '../features/download/DownloadPage';
import SupportPage from '../features/support/SupportPage';
import TutorialPage from '../features/tutorial/TutorialPage';
import { createSpaLocation, type ResolvedSpaLocation } from './router';
import { LoadingScreen, NotFoundScreen } from './screens';

const AccountPage = lazy(() => import('../features/account/AccountPage'));
const RunPage = lazy(() => import('../features/runs/RunPage'));
const SharedReviewPage = lazy(
  () => import('../features/runs/SharedReviewPage')
);
const CodexPage = lazy(() => import('../features/codex/CodexPage'));

const HeroOverviewPage = lazy(() =>
  import('./route-pages').then((module) => ({
    default: module.HeroOverviewPage
  }))
);

export default function App() {
  const spaLocation = useMemo(() => createSpaLocation(), []);
  const [location, setLocation] = useState<ResolvedSpaLocation>(() =>
    spaLocation.current()
  );

  useEffect(() => spaLocation.subscribe(setLocation), [spaLocation]);

  useEffect(() => {
    document.title = getPageTitle(location.route.page, location.locale);
    document.documentElement.lang = location.locale === 'zh' ? 'zh-CN' : 'en';
  }, [location.locale, location.route.page]);

  useEffect(() => {
    if (location.canonicalHref) {
      spaLocation.canonicalize();
    }
  }, [location.canonicalHref, spaLocation]);

  useEffect(() => {
    function handleClick(event: MouseEvent) {
      const target =
        event.target instanceof Element
          ? event.target.closest('a[href]')
          : null;
      if (!(target instanceof HTMLAnchorElement)) {
        return;
      }

      const handled = spaLocation.handleLinkClick({
        href: target.href,
        button: event.button,
        defaultPrevented: event.defaultPrevented,
        metaKey: event.metaKey,
        ctrlKey: event.ctrlKey,
        shiftKey: event.shiftKey,
        altKey: event.altKey,
        target: target.target,
        download: target.hasAttribute('download')
      });
      if (handled) {
        event.preventDefault();
      }
    }

    document.addEventListener('click', handleClick);
    return () => document.removeEventListener('click', handleClick);
  }, [spaLocation]);

  if (
    location.route.page === 'login' ||
    location.route.page === 'register' ||
    location.route.page === 'reset' ||
    location.route.page === 'account' ||
    location.route.page === 'records'
  ) {
    return (
      <Suspense fallback={null}>
        <AccountPage
          location={location}
          replacePage={spaLocation.replaceAccountPage}
        />
      </Suspense>
    );
  }

  if (location.route.page === 'run') {
    return (
      <Suspense fallback={null}>
        <RunPage
          location={location}
          replacePage={spaLocation.replaceAccountPage}
        />
      </Suspense>
    );
  }

  if (location.route.page === 'shared-review') {
    return (
      <Suspense fallback={null}>
        <SharedReviewPage location={location} />
      </Suspense>
    );
  }

  if (location.route.page === 'heroes') {
    return (
      <Suspense fallback={<LoadingScreen location={location} />}>
        <HeroOverviewPage
          location={location}
          onScopeChange={spaLocation.replaceScope}
        />
      </Suspense>
    );
  }

  if (location.route.page === 'codex') {
    return (
      <Suspense fallback={<LoadingScreen location={location} />}>
        <CodexPage
          location={location}
          onReplaceSearch={spaLocation.replaceSearch}
        />
      </Suspense>
    );
  }

  if (location.route.page === 'tutorial') {
    return <TutorialPage location={location} />;
  }

  if (location.route.page === 'download') {
    return <DownloadPage location={location} />;
  }

  if (location.route.page === 'support') {
    return <SupportPage location={location} />;
  }

  return <NotFoundScreen location={location} />;
}
