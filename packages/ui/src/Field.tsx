import { useId, type HTMLAttributes, type ReactNode, type Ref } from 'react';
import { cx } from './cx';

export interface FieldProps extends Omit<
  HTMLAttributes<HTMLDivElement>,
  'children'
> {
  label: ReactNode;
  /** Control `id` for `<label htmlFor>`. When omitted and `children` is not a render function, renders a `<span>` label. */
  htmlFor?: string;
  /** Wraps children in a horizontal `.bpp-field-row` flex container. */
  row?: boolean;
  ref?: Ref<HTMLDivElement>;
  children: ReactNode | ((controlId: string) => ReactNode);
}

export function Field({
  label,
  htmlFor,
  row = false,
  className,
  children,
  ...divProps
}: FieldProps) {
  const generatedId = useId();
  const isRenderFn = typeof children === 'function';
  const controlId = htmlFor ?? (isRenderFn ? generatedId : undefined);
  const content = isRenderFn ? children(controlId ?? generatedId) : children;

  return (
    <div {...divProps} className={cx('bpp-field', className)}>
      {controlId ? (
        <label htmlFor={controlId} className="bpp-field-label">
          {label}
        </label>
      ) : (
        <span className="bpp-field-label">{label}</span>
      )}
      {row ? <div className="bpp-field-row">{content}</div> : content}
    </div>
  );
}
