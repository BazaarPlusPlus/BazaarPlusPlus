import { useId } from 'react';
import {
  Dialog,
  DialogBody,
  DialogCard,
  DialogHeader
} from '@bazaarplusplus/ui';

import type { Locale } from '../../app/router';
import { fillCopy, getSiteCopy } from '../../content/site-copy';
import type { ReviewAchievements } from '../account/account-api';
import { ReviewIcon } from './ReviewIcon';
import {
  ACHIEVEMENT_TOTAL,
  earnedAchievements,
  REVIEW_BADGE_RARITY,
  REVIEW_BADGES,
  REVIEW_TAGS,
  REVIEW_TITLES,
  type ReviewBadgeRarity,
  type ReviewIconKind
} from './review-ids';

/** What one Run earned, to mark it in the catalog. */
export type CatalogRun = {
  title: string | null;
  badges: readonly string[];
  tags?: ReadonlySet<string>;
};

type Entry = {
  id: string;
  name: string;
  description: string;
  rarity?: { tier: ReviewBadgeRarity; label: string };
  /** "本局获得", "×3" or "未点亮"; null shows no mark. */
  mark: { text: string; state: 'earned' | 'count' | 'locked' } | null;
};

function Section({
  kind,
  heading,
  entries
}: {
  kind: ReviewIconKind;
  heading: string;
  entries: Entry[];
}) {
  const headingId = useId();
  return (
    <section aria-labelledby={headingId} className="flex flex-col gap-2">
      <h3
        id={headingId}
        className="text-bpp-small font-medium text-bpp-text-3 tabular-nums"
      >
        {heading} · {entries.length}
      </h3>
      <ul
        // oxlint-disable-next-line jsx-a11y/no-redundant-roles -- Safari drops the list role with list-style: none.
        role="list"
        className="bpp-review-catalog-grid"
      >
        {entries.map((entry) => (
          <li
            key={entry.id}
            className="bpp-review-catalog-item"
            data-state={entry.mark?.state}
          >
            <ReviewIcon
              kind={kind}
              id={entry.id}
              fallback={<span className="bpp-review-badge-dot" />}
            />
            <span className="flex min-w-0 flex-1 flex-col">
              <span className="flex flex-wrap items-center gap-x-2 gap-y-1">
                <strong className="text-bpp-small font-semibold text-bpp-text-1">
                  {entry.name}
                </strong>
                {entry.rarity && (
                  <span
                    className="bpp-review-rarity"
                    data-rarity={entry.rarity.tier}
                  >
                    {entry.rarity.label}
                  </span>
                )}
                {entry.mark && (
                  <span className="bpp-review-catalog-mark">
                    {entry.mark.text}
                  </span>
                )}
              </span>
              <span className="text-bpp-small text-bpp-text-2">
                {entry.description}
              </span>
            </span>
          </li>
        ))}
      </ul>
    </section>
  );
}

/**
 * Every title, badge and key-moment tag with how it is earned. With
 * `currentRun` it marks what that Run earned; with `achievements` it marks the
 * account's lifetime counts, which outlive the Runs that earned them.
 */
export function ReviewCatalogContent({
  locale,
  currentRun,
  achievements,
  layout = 'dialog'
}: {
  locale: Locale;
  currentRun?: CatalogRun;
  achievements?: ReviewAchievements | null;
  /** `page` lays the entries out in up to three columns. */
  layout?: 'dialog' | 'page';
}) {
  const copy = getSiteCopy(locale).account.review;
  const earned = achievements ? earnedAchievements(achievements) : null;
  const countOf = (kind: 'titles' | 'badges', id: string) =>
    earned?.find((entry) => entry.kind === kind && entry.id === id)?.count ?? 0;
  const mark = (
    kind: 'titles' | 'badges' | 'tags',
    id: string
  ): Entry['mark'] => {
    if (currentRun) {
      const has =
        kind === 'titles'
          ? currentRun.title === id
          : kind === 'badges'
            ? currentRun.badges.includes(id)
            : (currentRun.tags?.has(id) ?? false);
      return has ? { text: copy.catalog.earned, state: 'earned' } : null;
    }
    // The achievement counts carry no key-moment tags.
    if (!earned || kind === 'tags') return null;
    const count = countOf(kind, id);
    return count > 0
      ? { text: fillCopy(copy.catalog.count, { count }), state: 'count' }
      : { text: copy.catalog.locked, state: 'locked' };
  };
  return (
    <div className="bpp-review-catalog-content" data-layout={layout}>
      {achievements && earned && (
        <div className="bpp-review-catalog-summary">
          <div className="flex flex-wrap items-baseline justify-between gap-x-4 gap-y-1">
            <p className="bpp-review-catalog-progress">
              {fillCopy(copy.catalog.progress, {
                count: earned.length,
                total: ACHIEVEMENT_TOTAL
              })}
            </p>
            <p className="text-bpp-small text-bpp-text-2 tabular-nums">
              {fillCopy(copy.catalog.reviewed, {
                count: achievements.totalReviewed
              })}
            </p>
          </div>
          <span aria-hidden="true" className="bpp-review-catalog-meter">
            <span
              style={{
                inlineSize: `${(earned.length / ACHIEVEMENT_TOTAL) * 100}%`
              }}
            />
          </span>
        </div>
      )}
      <Section
        kind="titles"
        heading={copy.catalog.titles}
        entries={REVIEW_TITLES.map((id) => ({
          id,
          name: copy.titles[id].name,
          description: copy.titles[id].description,
          mark: mark('titles', id)
        }))}
      />
      <Section
        kind="badges"
        heading={copy.catalog.badges}
        entries={REVIEW_BADGES.map((id) => ({
          id,
          name: copy.badges[id].name,
          description: copy.badges[id].description,
          rarity: {
            tier: REVIEW_BADGE_RARITY[id],
            label: copy.catalog.rarity[REVIEW_BADGE_RARITY[id]]
          },
          mark: mark('badges', id)
        }))}
      />
      <Section
        kind="tags"
        heading={copy.catalog.tags}
        entries={REVIEW_TAGS.map((id) => ({
          id,
          name: copy.tags[id],
          description: copy.tagDescriptions[id],
          mark: mark('tags', id)
        }))}
      />
    </div>
  );
}

/** The catalog over a Run's review, marking what that Run earned. */
export function ReviewCatalogModal({
  locale,
  currentRun,
  onClose
}: {
  locale: Locale;
  currentRun: CatalogRun;
  onClose: () => void;
}) {
  const copy = getSiteCopy(locale).account.review;
  const titleId = useId();
  return (
    <Dialog onClose={onClose} labelledBy={titleId}>
      <DialogCard size="lg" className="bpp-review-catalog">
        <DialogHeader
          titleId={titleId}
          title={copy.catalog.title}
          onClose={onClose}
          closeLabel={copy.catalog.close}
        />
        <DialogBody>
          <ReviewCatalogContent locale={locale} currentRun={currentRun} />
        </DialogBody>
      </DialogCard>
    </Dialog>
  );
}

export default ReviewCatalogContent;
