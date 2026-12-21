import { useState } from 'react';
import { useOptionalCardCatalog } from './catalog';
import { gameTerms, type GameLocale } from './terms';
import type { CardStats } from './types';

const COMPACT_AMMO_THRESHOLD = 6;

export function describeCardStats(
  stats: CardStats | undefined,
  locale: GameLocale
): string | undefined {
  if (!stats) return undefined;
  const labels = gameTerms[locale].stats;
  const parts: string[] = [];
  for (const gem of stats.gems ?? []) {
    parts.push(`${labels[gem.kind]} ${gem.value}`);
  }
  if (stats.multicast && stats.multicast > 1) {
    parts.push(`${labels.multicast} ×${stats.multicast}`);
  }
  if (stats.ammo && stats.ammo.max > 0) {
    parts.push(`${labels.ammo} ${stats.ammo.current}/${stats.ammo.max}`);
  }
  return parts.length ? parts.join(locale === 'zh' ? '、' : ', ') : undefined;
}

export function CardStatsOverlay({
  stats,
  mode
}: {
  stats: CardStats;
  mode: 'native' | 'flat';
}) {
  const catalog = useOptionalCardCatalog();
  const [failedAssets, setFailedAssets] = useState<ReadonlySet<string>>(
    () => new Set()
  );

  const gems = stats.gems ?? [];
  const multicast =
    stats.multicast && stats.multicast > 1 ? stats.multicast : null;
  const soloMulticast = gems.length === 0 && multicast !== null;
  const ammo = stats.ammo && stats.ammo.max > 0 ? stats.ammo : null;
  if (!gems.length && !multicast && !ammo) return null;

  const markFailed = (url: string) => {
    setFailedAssets((prev) => {
      if (prev.has(url)) return prev;
      const next = new Set(prev);
      next.add(url);
      return next;
    });
  };
  const usable = (url: string | null | undefined) =>
    url && !failedAssets.has(url) ? url : null;

  if (mode === 'flat') {
    const multicastIcon = usable(catalog?.icon('multicast'));
    const ammoIcon = usable(catalog?.icon('ammo'));
    return (
      <span className="bpp-card-stats" data-mode="flat" aria-hidden="true">
        {(gems.length > 0 || multicast !== null) && (
          <span
            className="bpp-card-stats-flat bpp-card-stats-flat-top"
            data-solo-multicast={soloMulticast || undefined}
          >
            {gems.map((gem) => {
              const icon = usable(catalog?.icon(gem.kind));
              return (
                <span
                  key={gem.kind}
                  className="bpp-card-stat-pill"
                  data-stat={gem.kind}
                >
                  {icon && (
                    <img
                      className="bpp-card-stat-pill-icon"
                      src={icon}
                      alt=""
                      width={12}
                      height={12}
                      decoding="async"
                      loading="lazy"
                      onError={() => markFailed(icon)}
                    />
                  )}
                  <span>{gem.value}</span>
                </span>
              );
            })}
            {multicast !== null && (
              <span className="bpp-card-stat-pill" data-stat="multicast">
                {multicastIcon && (
                  <img
                    className="bpp-card-stat-pill-icon"
                    src={multicastIcon}
                    alt=""
                    width={12}
                    height={12}
                    decoding="async"
                    loading="lazy"
                    onError={() => markFailed(multicastIcon)}
                  />
                )}
                <span>×{multicast}</span>
              </span>
            )}
          </span>
        )}
        {ammo && (
          <span className="bpp-card-stats-flat bpp-card-stats-flat-bottom">
            <span className="bpp-card-stat-pill" data-stat="ammo">
              {ammoIcon && (
                <img
                  className="bpp-card-stat-pill-icon"
                  src={ammoIcon}
                  alt=""
                  width={12}
                  height={12}
                  decoding="async"
                  loading="lazy"
                  onError={() => markFailed(ammoIcon)}
                />
              )}
              <span>
                {ammo.current}/{ammo.max}
              </span>
            </span>
          </span>
        )}
      </span>
    );
  }

  const multicastPlate = usable(catalog?.chrome('multicast-plate'));
  const ammoBar = catalog?.chrome('ammo-bar') ?? null;
  const pipGlow = usable(catalog?.chrome('ammo-pip-glow'));
  const pipEmpty = usable(catalog?.chrome('ammo-pip-empty'));
  const compactAmmo = ammo !== null && ammo.max > COMPACT_AMMO_THRESHOLD;

  const renderPip = (loaded: boolean, key: number) => {
    const pipSrc = loaded ? pipGlow : pipEmpty;
    return pipSrc ? (
      <img
        key={key}
        className="bpp-card-ammo-pip"
        src={pipSrc}
        alt=""
        decoding="async"
        loading="lazy"
        onError={() => markFailed(pipSrc)}
      />
    ) : (
      <span
        key={key}
        className="bpp-card-ammo-pip"
        data-loaded={loaded ? 'true' : undefined}
      />
    );
  };

  return (
    <span className="bpp-card-stats" data-mode="native" aria-hidden="true">
      {(gems.length > 0 || multicast !== null) && (
        <span
          className="bpp-card-stats-top"
          data-solo-multicast={soloMulticast || undefined}
        >
          {gems.length > 0 && (
            <span className="bpp-card-gems" data-count={gems.length}>
              {gems.map((gem) => {
                const texture = usable(catalog?.chrome(`gem-${gem.kind}`));
                const digits = String(gem.value).length;
                const digitBucket =
                  digits >= 4 ? '4' : digits === 3 ? '3' : undefined;
                return (
                  <span
                    key={gem.kind}
                    className="bpp-card-gem"
                    data-gem={gem.kind}
                    data-textured={texture ? 'true' : undefined}
                  >
                    {texture && (
                      <img
                        className="bpp-card-gem-bg"
                        src={texture}
                        alt=""
                        decoding="async"
                        loading="lazy"
                        onError={() => markFailed(texture)}
                      />
                    )}
                    <span
                      key={gem.value}
                      className="bpp-card-gem-value"
                      data-digits={digitBucket}
                    >
                      {gem.value}
                    </span>
                  </span>
                );
              })}
            </span>
          )}
          {multicast !== null && (
            <span
              className="bpp-card-multicast"
              data-textured={multicastPlate ? 'true' : undefined}
            >
              {multicastPlate && (
                <img
                  className="bpp-card-multicast-bg"
                  src={multicastPlate}
                  alt=""
                  decoding="async"
                  loading="lazy"
                  onError={() => markFailed(multicastPlate)}
                />
              )}
              <span className="bpp-card-multicast-label">
                <span>×</span>
                {multicast}
              </span>
            </span>
          )}
        </span>
      )}
      {ammo && (
        <span
          className="bpp-card-ammo"
          data-textured={ammoBar ? 'true' : undefined}
          data-compact={compactAmmo ? 'true' : undefined}
          data-pips={compactAmmo ? undefined : ammo.max}
          style={
            ammoBar ? { borderImageSource: `url("${ammoBar}")` } : undefined
          }
        >
          {compactAmmo ? (
            <>
              {renderPip(ammo.current > 0, 0)}
              <span className="bpp-card-ammo-count">
                {ammo.current}/{ammo.max}
              </span>
            </>
          ) : (
            Array.from({ length: ammo.max }, (_, index) =>
              renderPip(index < ammo.current, index)
            )
          )}
        </span>
      )}
    </span>
  );
}
