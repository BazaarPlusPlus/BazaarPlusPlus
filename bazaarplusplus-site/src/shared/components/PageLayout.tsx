import type { ReactNode } from 'react';

import type { ResolvedSpaLocation } from '../../app/router';
import FooterCredit from './FooterCredit';
import { pageContainerClassName, type PageWidth } from './page-container';
import SiteHeader from './SiteHeader';

type PageLayoutProps = {
  location: ResolvedSpaLocation;
  width?: PageWidth;
  footerMeta?: ReactNode;
  busy?: boolean;
  children: ReactNode;
};

export default function PageLayout({
  location,
  width = 'info',
  footerMeta,
  busy,
  children
}: PageLayoutProps) {
  const container = pageContainerClassName(width);

  return (
    <div className="flex min-h-screen flex-col">
      <SiteHeader location={location} />

      <main
        aria-busy={busy || undefined}
        className={`${container} flex flex-1 flex-col gap-10 pt-10 pb-14 sm:gap-12 sm:pt-14`}
      >
        {children}
      </main>

      <footer className={container}>
        <div className="flex flex-wrap items-center justify-between gap-3 border-t border-bpp-line py-6 text-sm text-bpp-text-3">
          <FooterCredit locale={location.locale} />
          {footerMeta}
        </div>
      </footer>
    </div>
  );
}

type PageHeadingProps = {
  title: string;
  intro?: string;
  actions?: ReactNode;
  compact?: boolean;
};

export function PageHeading({
  title,
  intro,
  actions,
  compact = false
}: PageHeadingProps) {
  const reserveIntro = Boolean(intro) && !compact;
  return (
    <section
      className={
        compact
          ? 'flex flex-wrap items-center justify-between gap-3'
          : 'flex flex-col gap-5 sm:flex-row sm:items-end sm:justify-between'
      }
    >
      <div
        className={`flex max-w-3xl min-w-0 flex-col ${compact ? 'gap-1.5' : 'gap-3'}`}
      >
        <h1
          className={`text-bpp-display leading-[1.3] font-semibold tracking-[-0.01em] text-balance text-bpp-text-1 ${reserveIntro ? 'min-h-[2lh] sm:min-h-lh' : ''}`}
        >
          {title}
        </h1>
        {intro ? (
          <p
            className={`max-w-[62ch] text-bpp-body text-bpp-text-2 ${reserveIntro ? 'min-h-[2lh] sm:min-h-lh' : ''}`}
          >
            {intro}
          </p>
        ) : null}
      </div>
      {actions ? (
        <div className="flex shrink-0 flex-wrap items-center gap-2">
          {actions}
        </div>
      ) : null}
    </section>
  );
}

export function SectionHeading({
  id,
  children
}: {
  id?: string;
  children: ReactNode;
}) {
  return (
    <h2
      id={id}
      className="text-lg leading-[1.4] font-semibold text-balance text-bpp-text-1"
    >
      {children}
    </h2>
  );
}
