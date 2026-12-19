import {
  useCallback,
  useEffect,
  useId,
  useRef,
  useState,
  type FocusEvent,
  type PointerEvent,
  type ReactNode
} from 'react';
import { createPortal } from 'react-dom';
import { useIsomorphicLayoutEffect } from '../useIsomorphicLayoutEffect';

export type PreviewContent = ReactNode | (() => ReactNode);
export type PreviewPlacement = 'beside' | 'vertical';

const HOVER_OPEN_DELAY_MS = 160;
const WARM_WINDOW_MS = 250;

let lastPreviewActiveAt = 0;

function isWarm(): boolean {
  return Date.now() - lastPreviewActiveAt <= WARM_WINDOW_MS;
}

function markPreviewActive() {
  lastPreviewActiveAt = Date.now();
}

function Preview({
  anchor,
  id,
  placement,
  onDismiss,
  children
}: {
  anchor: HTMLElement;
  id: string;
  placement: PreviewPlacement;
  onDismiss: () => void;
  children: PreviewContent;
}) {
  const ref = useRef<HTMLDivElement>(null);
  const [fallback, setFallback] = useState(
    () =>
      typeof HTMLElement !== 'undefined' &&
      typeof HTMLElement.prototype.showPopover !== 'function'
  );

  useIsomorphicLayoutEffect(() => {
    const panel = ref.current;
    if (!panel) return;
    markPreviewActive();

    const supportsPopover = typeof panel.showPopover === 'function';
    if (supportsPopover) {
      try {
        setFallback(false);
        panel.showPopover();
      } catch {
        setFallback(true);
      }
    } else {
      setFallback(true);
    }

    const row = anchor.closest('.bpp-skill-strip, .bpp-day-summary-diffs');
    const place = () => {
      const gap = 8;
      const vw = window.innerWidth;
      const vh = window.innerHeight;
      const box = anchor.getBoundingClientRect();
      const { offsetWidth: width, offsetHeight: height } = panel;
      if (placement === 'vertical') {
        const bounds = row?.getBoundingClientRect() ?? box;
        const belowTop = Math.max(gap, bounds.bottom + gap);
        const aboveBottom = Math.min(vh - gap, bounds.top - gap);
        const belowSpace = vh - gap - belowTop;
        const aboveSpace = aboveBottom - gap;
        const fullHeight = panel.scrollHeight + height - panel.clientHeight;
        const below = belowSpace >= fullHeight || belowSpace >= aboveSpace;
        panel.style.maxHeight = `${Math.max(0, below ? belowSpace : aboveSpace)}px`;
        panel.style.left = `${Math.max(gap, Math.min(box.left, vw - width - gap))}px`;
        panel.style.top = `${below ? belowTop : aboveBottom - panel.offsetHeight}px`;
        return;
      }
      const left =
        box.right + gap + width <= vw
          ? box.right + gap
          : Math.max(gap, box.left - gap - width);
      const top = Math.max(gap, Math.min(box.top, vh - height - gap));
      panel.style.left = `${left}px`;
      panel.style.top = `${top}px`;
    };
    place();
    // The definition may arrive after the panel opens.
    const sizes =
      typeof ResizeObserver !== 'undefined' ? new ResizeObserver(place) : null;
    sizes?.observe(panel);
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === 'Escape') {
        event.preventDefault();
        onDismiss();
      }
    };
    window.addEventListener('scroll', place, true);
    window.addEventListener('resize', place);
    window.addEventListener('keydown', onKeyDown);
    return () => {
      markPreviewActive();
      sizes?.disconnect();
      window.removeEventListener('scroll', place, true);
      window.removeEventListener('resize', place);
      window.removeEventListener('keydown', onKeyDown);
      if (
        supportsPopover &&
        typeof panel.hidePopover === 'function' &&
        panel.matches(':popover-open')
      ) {
        panel.hidePopover();
      }
    };
  }, [anchor, placement, onDismiss]);

  const content = typeof children === 'function' ? children() : children;
  const node = (
    <div
      ref={ref}
      id={id}
      popover={fallback ? undefined : 'manual'}
      data-fallback={fallback ? 'true' : undefined}
      role="tooltip"
      className="bpp-card-preview"
    >
      {content}
    </div>
  );

  if (fallback && typeof document !== 'undefined') {
    return createPortal(node, document.body);
  }
  return node;
}

export function usePreview(
  preview: PreviewContent | undefined,
  placement: PreviewPlacement = 'beside'
) {
  const [anchor, setAnchor] = useState<HTMLElement | null>(null);
  const previewId = useId();
  const timerRef = useRef<ReturnType<typeof setTimeout> | null>(null);

  const clearTimer = useCallback(() => {
    if (timerRef.current !== null) {
      clearTimeout(timerRef.current);
      timerRef.current = null;
    }
  }, []);

  const dismiss = useCallback(() => {
    clearTimer();
    setAnchor(null);
  }, [clearTimer]);

  useEffect(() => clearTimer, [clearTimer]);

  if (!preview) return { hover: {}, panel: null };

  const handlers = {
    onPointerEnter: (event: PointerEvent<HTMLElement>) => {
      if (event.pointerType !== 'mouse') return;
      const target = event.currentTarget;
      clearTimer();
      if (isWarm()) {
        setAnchor(target);
        return;
      }
      timerRef.current = setTimeout(() => {
        timerRef.current = null;
        if (target.isConnected) setAnchor(target);
      }, HOVER_OPEN_DELAY_MS);
    },
    onPointerLeave: () => dismiss(),
    onFocus: (event: FocusEvent<HTMLElement>) => {
      if (event.currentTarget.matches(':focus-visible')) {
        clearTimer();
        setAnchor(event.currentTarget);
      }
    },
    onBlur: () => dismiss()
  };

  return {
    hover: {
      ...handlers,
      'aria-describedby': anchor ? previewId : undefined
    },
    panel: anchor && (
      <Preview
        id={previewId}
        anchor={anchor}
        placement={placement}
        onDismiss={dismiss}
      >
        {preview}
      </Preview>
    )
  };
}
