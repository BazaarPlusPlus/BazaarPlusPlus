import type { ButtonHTMLAttributes, Ref } from 'react';
import { cx } from './cx';

export interface FilterPillProps extends ButtonHTMLAttributes<HTMLButtonElement> {
  /** Whether the filter is currently active; maps to `aria-pressed`. */
  pressed?: boolean;
  ref?: Ref<HTMLButtonElement>;
}

export function FilterPill({
  pressed,
  type = 'button',
  className,
  'aria-pressed': ariaPressed,
  ...buttonProps
}: FilterPillProps) {
  return (
    <button
      {...buttonProps}
      type={type}
      aria-pressed={pressed ?? ariaPressed}
      className={cx('bpp-filter-pill', className)}
    />
  );
}
