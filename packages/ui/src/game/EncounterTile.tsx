import { useState, type ReactNode } from 'react';
import {
  CardArt,
  TierLabel,
  tierClass,
  usePreview,
  type GameCard
} from './Card';
import { VisitKindIcon } from './game-icons';

type EncounterArtwork = Pick<
  GameCard,
  'art' | 'encounterArt' | 'encounterKind' | 'tier'
>;

export function EncounterArt({
  encounter,
  compact = false,
  fallback
}: {
  encounter: EncounterArtwork;
  compact?: boolean;
  fallback?: ReactNode;
}) {
  const { art, encounterArt, encounterKind, tier } = encounter;
  const [failed, setFailed] = useState<string | null>(null);
  const pair =
    encounterArt && `${encounterArt.background} ${encounterArt.portrait}`;
  const layers = pair !== failed ? encounterArt : undefined;
  return (
    <span
      className={`bpp-encounter-art ${tierClass(tier)}`}
      data-compact={compact || undefined}
      data-layered={!!layers || undefined}
      aria-hidden="true"
    >
      <span className="bpp-encounter-scene">
        <span className="bpp-encounter-window">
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
      {layers && (
        <img
          className="bpp-encounter-portrait"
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

/** Shared identity for encounters and monsters. Pass only metadata known to the caller. */
export function EncounterTile({
  encounter,
  compact = false,
  meta,
  fallback
}: {
  encounter: EncounterArtwork &
    Pick<GameCard, 'name' | 'tierLabel' | 'onOpen' | 'preview'>;
  compact?: boolean;
  meta?: string | null;
  fallback?: ReactNode;
}) {
  const Tile = encounter.onOpen ? 'button' : 'span';
  const { hover, panel } = usePreview(encounter.preview);
  return (
    <>
      <Tile
        type={encounter.onOpen ? 'button' : undefined}
        onClick={encounter.onOpen}
        className="bpp-encounter-tile"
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
