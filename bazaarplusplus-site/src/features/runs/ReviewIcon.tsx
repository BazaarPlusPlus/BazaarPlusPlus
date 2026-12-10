import { useState, type ReactNode } from 'react';

import { reviewIconSrc, type ReviewIconKind } from './review-ids';

/**
 * Icons that failed to decode in this page view. A missing file can come back as
 * the SPA's index.html with status 200, so only a decoded image counts.
 */
const failed = new Set<string>();

/**
 * The icon from `public/review-icons/`, or `fallback` until it decodes and for
 * good when it does not. The box keeps one size in every state, so a missing
 * icon never shifts the layout; without a fallback it takes no space until the
 * icon arrives.
 */
export function ReviewIcon({
  kind,
  id,
  fallback = null
}: {
  kind: ReviewIconKind;
  id: string;
  fallback?: ReactNode;
}) {
  const src = reviewIconSrc(kind, id);
  const [state, setState] = useState<'loading' | 'loaded' | 'failed'>(() =>
    failed.has(src) ? 'failed' : 'loading'
  );
  if (state === 'failed' && fallback === null) return null;
  return (
    <span
      aria-hidden="true"
      className="bpp-review-icon"
      data-kind={kind}
      data-state={state}
      data-fallback={fallback === null ? undefined : true}
    >
      {state !== 'loaded' && fallback}
      {state !== 'failed' && (
        <img
          src={src}
          alt=""
          loading="lazy"
          decoding="async"
          draggable={false}
          onLoad={() => setState('loaded')}
          onError={() => {
            failed.add(src);
            setState('failed');
          }}
        />
      )}
    </span>
  );
}
