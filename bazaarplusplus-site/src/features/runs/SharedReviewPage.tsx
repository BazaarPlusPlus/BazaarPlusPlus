import { useEffect, useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Button, StatusPanel } from '@bazaarplusplus/ui';
import {
  CardCatalog,
  fillTerm,
  gameTerms,
  heroName
} from '@bazaarplusplus/ui/game';

import type { ResolvedSpaLocation } from '../../app/router';
import { fillCopy, getSiteCopy } from '../../content/site-copy';
import PageLayout from '../../shared/components/PageLayout';
import { siteCardSource } from '../../shared/lib/card-source';
import { fetchSharedRunReview } from '../account/account-api';
import { RunOutcome } from '../account/account-ui';
import { RunHeroMark } from './RunHeroMark';
import { RunReviewView } from './RunReview';
import { decodeRunReview, decodeSharedReviewMeta } from './run-review';

function CopyIdButton({
  shareId,
  label,
  copied
}: {
  shareId: string;
  label: string;
  copied: string;
}) {
  const [done, setDone] = useState(false);
  const timer = useRef<ReturnType<typeof setTimeout> | null>(null);
  useEffect(
    () => () => {
      if (timer.current) clearTimeout(timer.current);
    },
    []
  );
  return (
    <Button
      size="sm"
      variant="ghost"
      onClick={async () => {
        try {
          await navigator.clipboard.writeText(shareId);
        } catch {
          return;
        }
        setDone(true);
        if (timer.current) clearTimeout(timer.current);
        timer.current = setTimeout(() => setDone(false), 2000);
      }}
    >
      {done ? copied : label}
    </Button>
  );
}

/** A review the owner made public: no sign-in, read only. */
export default function SharedReviewPage({
  location
}: {
  location: ResolvedSpaLocation;
}) {
  const { locale } = location;
  const site = getSiteCopy(locale);
  const copy = site.account.review;
  const terms = gameTerms[locale];
  const shareId =
    location.route.page === 'shared-review' ? location.route.shareId : '';
  const shared = useQuery({
    queryKey: ['shared-review', shareId],
    queryFn: async ({ signal }) => {
      const body = await fetchSharedRunReview(shareId, signal);
      return body === null
        ? null
        : {
            review: decodeRunReview(body),
            meta: decodeSharedReviewMeta(body, shareId)
          };
    },
    staleTime: 5 * 60_000,
    retry: false
  });

  const data = shared.data;
  return (
    <PageLayout location={location} width="wide" busy={shared.isPending}>
      {shared.isPending && (
        <StatusPanel kind="loading" compact title={site.account.loading} />
      )}
      {shared.isError && (
        <StatusPanel
          kind="error"
          title={copy.shared.loadError}
          actions={
            <Button onClick={() => void shared.refetch()}>
              {site.account.retry}
            </Button>
          }
        />
      )}
      {data === null && (
        <StatusPanel
          kind="not-found"
          headingLevel={1}
          title={copy.shared.notFound}
        />
      )}
      {data && (
        <CardCatalog source={siteCardSource} locale={locale} key={shareId}>
          <div className="flex flex-col gap-3">
            <div className="flex flex-wrap items-center gap-3">
              <RunHeroMark heroKey={data.meta.hero} />
              <h1 className="text-bpp-display leading-[1.3] font-semibold text-bpp-text-1">
                {data.meta.hero ? heroName(data.meta.hero, locale) : '—'}
              </h1>
              {data.meta.wins !== null && (
                <RunOutcome
                  locale={locale}
                  victories={data.meta.wins}
                  prestige={data.meta.prestige}
                />
              )}
            </div>
            <div className="flex flex-wrap items-center gap-x-4 gap-y-1 text-bpp-small tabular-nums">
              {data.meta.wins !== null && data.meta.losses !== null && (
                <span className="text-bpp-text-2">
                  {fillCopy(site.account.winLoss, {
                    wins: data.meta.wins,
                    losses: data.meta.losses
                  })}
                </span>
              )}
              {data.meta.days !== null && (
                <span className="text-bpp-text-2">
                  {fillTerm(terms.day, { n: data.meta.days })}
                </span>
              )}
              <span className="bpp-share-id">
                <span className="bpp-share-id-value">
                  {fillCopy(copy.share.shareId, { id: data.meta.shareId })}
                </span>
                <CopyIdButton
                  shareId={data.meta.shareId}
                  label={copy.share.copyId}
                  copied={copy.share.copied}
                />
              </span>
            </div>
          </div>
          <RunReviewView
            review={data.review}
            locale={locale}
            share={{
              hero: data.meta.hero,
              wins: data.meta.wins,
              losses: data.meta.losses,
              days: data.meta.days,
              shareId: data.meta.shareId
            }}
          />
        </CardCatalog>
      )}
    </PageLayout>
  );
}
