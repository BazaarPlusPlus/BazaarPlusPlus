import type { ReactNode } from 'react';
import { PageHeader } from '@bazaarplusplus/ui';

export function PageShell({
  title,
  leading,
  meta,
  action,
  className,
  children
}: {
  title: string;
  leading?: ReactNode;
  meta?: ReactNode;
  action?: ReactNode;
  className?: string;
  children: ReactNode;
}) {
  return (
    <div className={className ? `bpp-page ${className}` : 'bpp-page'}>
      <PageHeader title={title} leading={leading} meta={meta} action={action} />
      {children}
    </div>
  );
}
