import { useState, type ReactNode } from 'react';
import { cx } from '../cx';
import {
  CardArt,
  TierLabel,
  tierClass,
  usePreview,
  type GameCard
} from './Card';
import { useOptionalCardCatalog } from './catalog';
import { VisitKindIcon } from './game-icons';

type EncounterArtwork = Pick<
  GameCard,
  'art' | 'encounterArt' | 'encounterKind' | 'tier'
>;

export function EncounterArt({
  encounter,
  compact = false,
  fallback,
  className
}: {
  encounter: EncounterArtwork;
  compact?: boolean;
  fallback?: ReactNode;
  className?: string;
}) {
  const { art, encounterArt, encounterKind, tier } = encounter;
  const catalog = useOptionalCardCatalog();
  const [failedChrome, setFailedChrome] = useState<string | null>(null);
  const step = encounterKind === 'step';
  const frame = step
    ? catalog?.chrome('frame-reward')
    : tier && catalog?.chrome(`frame-${tier.toLowerCase()}-encounter`);
  const mask =
    frame &&
    catalog?.chrome(step ? 'frame-reward-mask' : 'frame-encounter-mask');
  const native =
    frame && mask && failedChrome !== frame && failedChrome !== mask;
  const aperture = native ? `url(${JSON.stringify(mask)})` : undefined;
  // Let hair and hats cross the arch while keeping the sides and sill masked.
  const portraitMask =
    aperture && `${aperture}, linear-gradient(black 25%, transparent 25%)`;
  const [failed, setFailed] = useState<string | null>(null);
  const pair =
    encounterArt && `${encounterArt.background} ${encounterArt.portrait}`;
  const layers = !step && pair !== failed ? encounterArt : undefined;
  return (
    <span
      className={cx(
        'bpp-encounter-art',
        step && 'bpp-reward-art',
        tierClass(tier),
        className
      )}
      data-compact={compact || undefined}
      data-frame={native ? (step ? 'reward' : 'native') : undefined}
      data-layered={!!layers || undefined}
      aria-hidden="true"
    >
      {step ? (
        <span
          className="bpp-reward-icon"
          style={{ maskImage: aperture, WebkitMaskImage: aperture }}
        >
          <CardArt
            src={art}
            alt=""
            fallback={fallback ?? <VisitKindIcon kind="loot" />}
          />
        </span>
      ) : (
        <span className="bpp-encounter-scene">
          <span
            className="bpp-encounter-window"
            style={{ maskImage: aperture, WebkitMaskImage: aperture }}
          >
            {layers ? (
              <img
                className="bpp-card-art"
                src={layers.background}
                alt=""
                loading="lazy"
                decoding="async"
                onError={() => setFailed(pair ?? null)}
              />
            ) : (
              <CardArt
                src={art}
                alt=""
                fallback={
                  fallback ?? (
                    <VisitKindIcon kind={encounterKind ?? 'encounter'} />
                  )
                }
              />
            )}
          </span>
        </span>
      )}
      {native && (
        <>
          {/* CSS masks have no error event. Match the mask's anonymous CORS request. */}
          <img
            hidden
            src={mask}
            alt=""
            crossOrigin="anonymous"
            onError={() => setFailedChrome(mask)}
          />
          <img
            className={step ? 'bpp-reward-frame' : 'bpp-encounter-frame'}
            src={frame}
            alt=""
            onError={() => setFailedChrome(frame)}
          />
        </>
      )}
      {layers && (
        <img
          className="bpp-encounter-portrait"
          style={{ maskImage: portraitMask, WebkitMaskImage: portraitMask }}
          data-full-bleed={layers.fullBleed || undefined}
          src={layers.portrait}
          alt=""
          loading="lazy"
          decoding="async"
          onError={() => setFailed(pair ?? null)}
        />
      )}
    </span>
  );
}

/** Shared identity for encounters, monsters and reward choices. Pass only metadata known to the caller. */
export function EncounterTile({
  encounter,
  compact = false,
  meta,
  fallback,
  className
}: {
  encounter: EncounterArtwork &
    Pick<GameCard, 'name' | 'tierLabel' | 'onOpen' | 'preview'>;
  compact?: boolean;
  meta?: string | null;
  fallback?: ReactNode;
  className?: string;
}) {
  const Tile = encounter.onOpen ? 'button' : 'span';
  const { hover, panel } = usePreview(encounter.preview);
  return (
    <>
      <Tile
        type={encounter.onOpen ? 'button' : undefined}
        onClick={encounter.onOpen}
        className={cx('bpp-encounter-tile', className)}
        data-compact={compact || undefined}
        {...hover}
      >
        <EncounterArt
          encounter={encounter}
          compact={compact}
          fallback={fallback}
        />
        <span className="bpp-encounter-copy">
          <strong>{encounter.name}</strong>
          <TierLabel label={encounter.tierLabel} />
          {meta && <span className="bpp-encounter-meta">{meta}</span>}
        </span>
      </Tile>
      {panel}
    </>
  );
}
