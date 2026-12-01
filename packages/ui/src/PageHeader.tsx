import type { HTMLAttributes, ReactNode } from 'react';
import { cx } from './cx';

export interface PageHeaderProps extends Omit<
  HTMLAttributes<HTMLDivElement>,
  'title'
> {
  title: string;
  /** Heading level for the page title (default `2`). */
  headingLevel?: 1 | 2 | 3;
  /** Rendered before the title, e.g. a back button. */
  leading?: ReactNode;
  meta?: ReactNode;
  action?: ReactNode;
}

export function PageHeader({
  title,
  headingLevel = 2,
  leading,
  meta,
  action,
  className,
  ...rest
}: PageHeaderProps) {
  const Heading = `h${headingLevel}` as const;
  return (
    <div {...rest} className={cx('bpp-page-header', className)}>
      {leading}
      <Heading data-page-heading tabIndex={-1} className="bpp-page-title">
        {title}
      </Heading>
      {meta && <span className="bpp-page-meta">{meta}</span>}
      {action && <div className="bpp-page-actions">{action}</div>}
    </div>
  );
}
