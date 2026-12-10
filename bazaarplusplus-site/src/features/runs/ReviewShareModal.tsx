import { useEffect, useId, useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import {
  Button,
  Dialog,
  DialogBody,
  DialogCard,
  DialogHeader,
  StatusPanel
} from '@bazaarplusplus/ui';
import {
  fillTerm,
  gameTerms,
  heroName,
  useCardCatalog
} from '@bazaarplusplus/ui/game';

import { SITE_ORIGIN, sharedReviewHref, type Locale } from '../../app/router';
import { fillCopy, getSiteCopy } from '../../content/site-copy';
import { getHeroColor } from '../../shared/lib/heroes';
import { createRunReviewShare } from '../account/account-api';
import { ACCOUNT_QUERY } from '../account/account-ui';
import { displayRunBadges, known } from './review-ids';
import type { ShareCardArt, ShareCardModel } from './review-share-card';
import {
  choiceKindLabel,
  highlightChoices,
  matchHeadline,
  offerCardInput,
  type ReviewChoice,
  type ReviewOffer,
  type ReviewShareSource,
  type RunReview,
  signedPercent,
  winRateCurve,
  winRateSwing
} from './run-review';

type Names = (templateId: string) => string | null;
/** The catalog art of an offer, as the page draws it. */
type OfferArt = (
  offer: ReviewOffer,
  kind: ReviewChoice['kind']
) => ShareCardArt | null;

/** Everything the card prints, in the page's locale. */
export function shareCardModel({
  review,
  source,
  locale,
  names,
  art = () => null,
  heroPortrait = null,
  shareId,
  origin
}: {
  review: RunReview;
  source: ReviewShareSource;
  locale: Locale;
  names: Names;
  art?: OfferArt;
  heroPortrait?: string | null;
  shareId: string | null;
  origin: string;
}): ShareCardModel {
  const site = getSiteCopy(locale);
  const copy = site.account.review;
  const terms = gameTerms[locale];
  const record = [
    source.wins !== null && source.losses !== null
      ? fillCopy(site.account.winLoss, {
          wins: source.wins,
          losses: source.losses
        })
      : null,
    source.days !== null ? fillTerm(terms.day, { n: source.days }) : null
  ].filter((part): part is string => part !== null);
  const title = known(copy.titles, review.title);
  const headline = matchHeadline(review);
  const curve = winRateCurve(review, source.wins);
  const highlighted = new Set(review.highlights);
  const href = shareId === null ? null : sharedReviewHref(shareId, locale);
  const url = href === null ? null : new URL(href, origin);
  return {
    heading: copy.heading,
    hero: source.hero ? heroName(source.hero, locale) : '—',
    heroColor: getHeroColor(source.hero ?? ''),
    heroPortrait,
    record: record.length > 0 ? record.join(' · ') : null,
    titleId: title ? review.title : null,
    titleName: title?.name ?? null,
    titleDescription: title?.description ?? null,
    matchLabel: copy.matchLabel,
    score: headline?.value ?? copy.tooFew,
    scoreMissing: headline === null,
    detail: headline
      ? fillCopy(copy.matchRates, headline.rates)
      : fillCopy(copy.choices, { count: review.scoredChoices }),
    badges: displayRunBadges(review.badges).map((id) => ({
      id,
      name: copy.badges[id].name
    })),
    curveHeading: copy.winRateChart,
    curve: curve && {
      slots: curve.slots,
      points: curve.points,
      days: curve.days.map(({ day, slot }) => ({
        slot,
        label: fillTerm(terms.day, { n: day })
      })),
      marks: curve.hours.flatMap(({ choice, end }) =>
        highlighted.has(choice.index)
          ? [{ slot: end.slot, value: end.value, tag: choice.tag }]
          : []
      ),
      summary: fillCopy(copy.winRateSummary, {
        peak: curve.peak,
        final: curve.outcome ?? curve.final
      })
    },
    momentsHeading: copy.keyMoments,
    aiFirstLabel: copy.recommended,
    moments: highlightChoices(review)
      .slice(0, 3)
      .map((choice) => {
        const picked =
          choice.picked === null ? null : choice.offers[choice.picked];
        const kind = choiceKindLabel(choice.kind, terms);
        const pickedBase = (picked && names(picked.templateId)) ?? kind;
        const pickedLabel =
          picked && picked.winRate !== null
            ? `${pickedBase} · ${picked.winRate}%`
            : pickedBase;
        const tagLabel = known(copy.tags, choice.tag) ?? null;
        const swing = winRateSwing(choice);
        return {
          when: `${fillTerm(terms.day, { n: choice.day })} · ${fillTerm(terms.replay.hour, { n: choice.hour })}`,
          tag: tagLabel ? choice.tag : null,
          tagLabel,
          winRateDelta: swing
            ? fillCopy(copy.winRateDelta, {
                delta: signedPercent(swing.delta, locale)
              })
            : null,
          winRateTone: swing?.tone ?? null,
          // A name the catalog lacks reads as the kind of choice, not as an id.
          name: pickedLabel,
          pickedArt: picked ? art(picked, choice.kind) : null,
          altOptions: choice.offers.flatMap((offer, index) =>
            index === choice.picked
              ? []
              : [
                  {
                    name: names(offer.templateId) ?? kind,
                    art: art(offer, choice.kind),
                    aiFirst: choice.scorable && index === choice.recommended,
                    winRate: offer.winRate
                  }
                ]
          )
        };
      }),
    brand: site.common.brand.name,
    shareUrl: url?.href ?? null,
    shareUrlText: url ? `${url.host}${url.pathname}${url.search}` : null,
    shareIdText: shareId ? fillCopy(copy.share.shareId, { id: shareId }) : null
  };
}

type Copied = 'image' | 'link' | 'id';

/** The share dialog: mints the share id when needed, then draws and offers the card. */
export default function ReviewShareModal({
  review,
  source,
  locale,
  onClose
}: {
  review: RunReview;
  source: ReviewShareSource;
  locale: Locale;
  onClose: () => void;
}) {
  const copy = getSiteCopy(locale).account.review.share;
  const titleId = useId();
  const { card: catalogCard, name, heroIcon } = useCardCatalog();
  const mint = useQuery({
    queryKey: [...ACCOUNT_QUERY, 'review-share', source.runId],
    queryFn: () => createRunReviewShare(source.runId as string),
    enabled: source.shareId === undefined && source.runId !== undefined,
    staleTime: Infinity,
    retry: false
  });
  const shareId = source.shareId ?? mint.data?.shareId ?? null;
  const minting =
    source.shareId === undefined &&
    source.runId !== undefined &&
    mint.isPending;
  const model = minting
    ? null
    : shareCardModel({
        review,
        source,
        locale,
        names: name,
        art: (offer, kind) => {
          const shown = catalogCard(offerCardInput(kind, offer));
          const layers = shown.encounterArt;
          if (layers) {
            return {
              src: layers.background,
              portrait: layers.portrait,
              fullBleed: layers.fullBleed ?? false
            };
          }
          return shown.art
            ? { src: shown.art, portrait: null, fullBleed: false }
            : null;
        },
        heroPortrait: heroIcon(source.hero, 'portrait'),
        shareId,
        origin: SITE_ORIGIN
      });
  const modelKey = model === null ? null : JSON.stringify(model);

  // Keyed by the model it shows, so a changed model never shows a stale card.
  const [drawn, setDrawn] = useState<{
    key: string;
    card: { blob: Blob; url: string } | null;
  } | null>(null);
  const current = drawn !== null && drawn.key === modelKey ? drawn : null;
  const card = current?.card ?? null;
  const renderFailed = current !== null && current.card === null;
  const [copied, setCopied] = useState<Copied | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const timer = useRef<ReturnType<typeof setTimeout> | null>(null);

  useEffect(() => {
    if (modelKey === null) return;
    let cancelled = false;
    let url: string | null = null;
    void (async () => {
      let blob: Blob;
      try {
        const module = await import('./review-share-card');
        blob = await module.renderReviewShareCard(
          JSON.parse(modelKey) as ShareCardModel
        );
      } catch {
        if (!cancelled) setDrawn({ key: modelKey, card: null });
        return;
      }
      if (cancelled) return;
      url = URL.createObjectURL(blob);
      setDrawn({ key: modelKey, card: { blob, url } });
    })();
    return () => {
      cancelled = true;
      if (url) URL.revokeObjectURL(url);
    };
  }, [modelKey]);

  useEffect(
    () => () => {
      if (timer.current) clearTimeout(timer.current);
    },
    []
  );

  function flash(what: Copied) {
    setNotice(null);
    setCopied(what);
    if (timer.current) clearTimeout(timer.current);
    timer.current = setTimeout(() => setCopied(null), 2000);
  }

  async function copyText(text: string, what: Copied) {
    try {
      await navigator.clipboard.writeText(text);
      flash(what);
    } catch {
      setNotice(copy.copyFailed);
    }
  }

  async function copyImage() {
    if (!card) return;
    if (
      typeof ClipboardItem === 'undefined' ||
      typeof navigator.clipboard?.write !== 'function'
    ) {
      setNotice(copy.imageUnsupported);
      return;
    }
    try {
      await navigator.clipboard.write([
        new ClipboardItem({ 'image/png': card.blob })
      ]);
      flash('image');
    } catch {
      setNotice(copy.imageUnsupported);
    }
  }

  const label = (what: Copied, text: string) =>
    copied === what ? copy.copied : text;
  const shareUrl = model?.shareUrl ?? null;

  return (
    <Dialog onClose={onClose} labelledBy={titleId}>
      <DialogCard size="lg" className="bpp-share-dialog">
        <DialogHeader
          titleId={titleId}
          title={copy.title}
          onClose={onClose}
          closeLabel={copy.close}
        />
        <DialogBody>
          <div className="bpp-share-preview" aria-busy={!card && !renderFailed}>
            {card ? (
              <img
                src={card.url}
                alt={copy.preview}
                width={1080}
                height={1350}
              />
            ) : renderFailed ? (
              <StatusPanel kind="error" compact title={copy.renderError} />
            ) : (
              <StatusPanel
                kind="loading"
                compact
                title={minting ? copy.minting : copy.rendering}
              />
            )}
          </div>
          {mint.isError && (
            <p className="text-bpp-small text-bpp-text-3">{copy.linkError}</p>
          )}
          {shareId && (
            <div className="bpp-share-id">
              <span className="bpp-share-id-value">
                {fillCopy(copy.shareId, { id: shareId })}
              </span>
            </div>
          )}
          <div className="bpp-share-actions">
            <Button
              variant="primary"
              disabled={!card}
              onClick={() => void copyImage()}
            >
              {label('image', copy.copyImage)}
            </Button>
            {card ? (
              <Button
                href={card.url}
                download={`bpp-review-${shareId ?? 'card'}.png`}
              >
                {copy.savePng}
              </Button>
            ) : (
              <Button disabled>{copy.savePng}</Button>
            )}
            {shareUrl && (
              <Button onClick={() => void copyText(shareUrl, 'link')}>
                {label('link', copy.copyLink)}
              </Button>
            )}
            {shareId && (
              <Button onClick={() => void copyText(shareId, 'id')}>
                {label('id', copy.copyId)}
              </Button>
            )}
          </div>
          <p
            role="status"
            className="text-bpp-small text-bpp-text-3"
            hidden={notice === null}
          >
            {notice}
          </p>
        </DialogBody>
      </DialogCard>
    </Dialog>
  );
}
