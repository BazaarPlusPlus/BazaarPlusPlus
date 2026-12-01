import { getSiteCopy } from '../content/site-copy';
import { Button, StatusPanel } from '@bazaarplusplus/ui';
import { RefreshIcon } from '../shared/components/icons';
import PageLayout, { PageHeading } from '../shared/components/PageLayout';
import type { ResolvedSpaLocation } from './router';

export function LoadingScreen({ location }: { location: ResolvedSpaLocation }) {
  const copy = getSiteCopy(location.locale);
  const isCodex = location.route.page === 'codex';
  const heading = isCodex ? copy.codex.title : copy.stats.heroes.title;
  const title = isCodex ? copy.codex.loadingTitle : copy.common.loading.title;
  const body = isCodex ? copy.codex.loadingBody : copy.common.loading.body;

  return (
    <PageLayout location={location} width="wide" busy>
      <PageHeading title={heading} />
      <StatusPanel
        kind="loading"
        title={title}
        body={body}
        progressLabel={copy.common.loading.progressAriaLabel}
      />
    </PageLayout>
  );
}

export function ErrorScreen({
  location,
  onRetry,
  retrying = false
}: {
  location: ResolvedSpaLocation;
  onRetry: () => void;
  retrying?: boolean;
}) {
  const copy = getSiteCopy(location.locale);
  const errorCopy = copy.common.error;

  return (
    <PageLayout location={location} width="wide">
      <PageHeading title={copy.stats.heroes.title} />
      <StatusPanel
        kind="error"
        title={errorCopy.title}
        body={errorCopy.body}
        actions={
          <Button
            variant="primary"
            icon={<RefreshIcon />}
            busy={retrying}
            onClick={onRetry}
          >
            {errorCopy.retry}
          </Button>
        }
      />
    </PageLayout>
  );
}

export function NotFoundScreen({
  location
}: {
  location: ResolvedSpaLocation;
}) {
  const copy = getSiteCopy(location.locale).common.notFound;

  return (
    <PageLayout location={location}>
      <StatusPanel
        kind="not-found"
        headingLevel={1}
        title={copy.title}
        actions={
          <Button href={location.navigation.heroesHref}>
            {copy.backToHeroes}
          </Button>
        }
      />
    </PageLayout>
  );
}
