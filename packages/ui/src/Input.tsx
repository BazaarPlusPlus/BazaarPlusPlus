import type { InputHTMLAttributes, Ref } from 'react';
import { cx } from './cx';

export interface InputProps extends InputHTMLAttributes<HTMLInputElement> {
  ref?: Ref<HTMLInputElement>;
}

export function Input({ className, ...inputProps }: InputProps) {
  return <input {...inputProps} className={cx('bpp-input', className)} />;
}
