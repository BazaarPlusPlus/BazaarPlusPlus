import type { HTMLAttributes, ReactNode } from 'react';
import { cx } from './cx';

export type BadgeTone = 'ok' | 'warn' | 'bad' | 'busy' | 'neutral' | 'accent';

export interface BadgeProps extends HTMLAttributes<HTMLSpanElement> {
  tone?: BadgeTone;
  /** Pass false for neutral facts such as a region or snapshot label. */
  dot?: boolean;
  children: ReactNode;
}

export function Badge({
  tone = 'neutral',
  dot = true,
  className,
  children,
  ...rest
}: BadgeProps) {
  return (
    <span
      {...rest}
      className={cx(
        'bpp-badge',
        `bpp-badge-${tone}`,
        !dot && 'no-dot',
        className
      )}
    >
      {children}
    </span>
  );
}
