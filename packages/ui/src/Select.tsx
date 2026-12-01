import type { Ref, SelectHTMLAttributes } from 'react';
import { cx } from './cx';

export interface SelectProps extends SelectHTMLAttributes<HTMLSelectElement> {
  /** Extra classes forwarded to the inner `<select>` element. */
  selectClassName?: string;
  ref?: Ref<HTMLSelectElement>;
}

export function Select({
  className,
  selectClassName,
  children,
  ...selectProps
}: SelectProps) {
  return (
    <span className={cx('bpp-select-wrap', className)}>
      <select {...selectProps} className={cx('bpp-select', selectClassName)}>
        {children}
      </select>
      <svg
        aria-hidden="true"
        width={14}
        height={14}
        fill="none"
        stroke="currentColor"
        strokeLinecap="round"
        strokeLinejoin="round"
        strokeWidth="2"
        viewBox="0 0 24 24"
      >
        <path d="m6 9 6 6 6-6" />
      </svg>
    </span>
  );
}
