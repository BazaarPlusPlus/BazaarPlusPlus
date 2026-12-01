import { useId, useMemo, useState, type ReactNode } from 'react';
import { useQuery } from '@tanstack/react-query';

import {
  Badge,
  Button,
  Dialog,
  DialogBody,
  DialogCard,
  DialogHeader
} from '@bazaarplusplus/ui';
import { ExternalLinkIcon } from '../../shared/components/icons';
import InfoPageShell from '../../shared/components/InfoPageShell';
import { SectionHeading } from '../../shared/components/PageLayout';
import type { ResolvedSpaLocation } from '../../app/router';
import {
  getSiteCopy,
  KOFI_URL,
  type SupportPageCopy
} from '../../content/site-copy';
import {
  loadSupporters,
  orderSupportersForDisplay,
  type Supporter
} from './supporters-data';
import wechatPayQrSvg from '../../../../bazaarplusplus-installer/static/support/wechat-pay.svg?raw';

type SupportPageProps = {
  location: ResolvedSpaLocation;
};

const SUPPORTER_SKELETON_WIDTHS = [
  'w-20',
  'w-24',
  'w-28',
  'w-16',
  'w-32',
  'w-24',
  'w-20',
  'w-28'
];

function tierClassName(tier: number): string {
  if (tier >= 4) {
    return 'border-bpp-accent-line bg-bpp-accent-subtle font-semibold text-bpp-text-1';
  }
  if (tier === 3) {
    return 'border-bpp-line-strong bg-bpp-panel font-medium text-bpp-text-1';
  }
  if (tier === 2) {
    return 'border-bpp-line bg-bpp-panel text-bpp-text-2';
  }
  return 'border-dashed border-bpp-line-strong text-bpp-text-2';
}

type SupportersBodyProps = {
  copy: SupportPageCopy['supporters'];
  isLoading: boolean;
  isError: boolean;
  ordered: Supporter[];
};

function SupportersBody({
  copy,
  isLoading,
  isError,
  ordered
}: SupportersBodyProps) {
  if (isLoading) {
    return (
      <ul
        className="flex flex-wrap gap-2"
        aria-busy="true"
        aria-label={copy.heading}
      >
        {SUPPORTER_SKELETON_WIDTHS.map((width, index) => (
          <li
            key={index}
            className={`h-9 ${width} rounded-full bg-bpp-hover motion-safe:animate-pulse`}
          />
        ))}
      </ul>
    );
  }

  if (isError) {
    return <p className="text-bpp-body text-bpp-text-2">{copy.errorNote}</p>;
  }

  if (ordered.length === 0) {
    return <p className="text-bpp-body text-bpp-text-2">{copy.emptyNote}</p>;
  }

  return (
    <ul className="flex flex-wrap gap-2">
      {ordered.map((supporter, index) => (
        <li
          key={`${supporter.name}:${index}`}
          className={`inline-flex h-9 items-center rounded-full border px-3.5 text-bpp-body ${tierClassName(supporter.tier)}`}
        >
          {supporter.name}
        </li>
      ))}
    </ul>
  );
}

function SupportOption({
  title,
  regionLabel,
  description,
  action
}: {
  title: string;
  regionLabel: string;
  description: string;
  action: ReactNode;
}) {
  return (
    <article className="bpp-panel flex min-w-0 flex-col gap-4 p-6">
      <div className="flex items-center justify-between gap-3">
        <SectionHeading>{title}</SectionHeading>
        <Badge dot={false}>{regionLabel}</Badge>
      </div>
      <p className="text-bpp-body text-bpp-text-2">{description}</p>
      <div className="mt-auto pt-2">{action}</div>
    </article>
  );
}

export default function SupportPage({ location }: SupportPageProps) {
  const { locale } = location;
  const copy = getSiteCopy(locale).support;
  const [wechatOpen, setWechatOpen] = useState(false);
  const wechatTitleId = useId();
  const supportersHeadingId = useId();

  const { data, isLoading, isError } = useQuery({
    queryKey: ['supporters'],
    queryFn: ({ signal }) => loadSupporters(signal)
  });

  const orderedSupporters = useMemo(
    () => (data ? orderSupportersForDisplay(data) : []),
    [data]
  );

  return (
    <InfoPageShell location={location} title={copy.title} intro={copy.intro}>
      <section className="grid gap-4 md:grid-cols-2">
        <SupportOption
          title={copy.wechat.title}
          regionLabel={copy.wechat.regionLabel}
          description={copy.wechat.description}
          action={
            <Button variant="primary" onClick={() => setWechatOpen(true)}>
              {copy.wechat.actionLabel}
            </Button>
          }
        />
        <SupportOption
          title={copy.kofi.title}
          regionLabel={copy.kofi.regionLabel}
          description={copy.kofi.description}
          action={
            <Button
              href={KOFI_URL}
              target="_blank"
              rel="noreferrer"
              icon={<ExternalLinkIcon />}
            >
              {copy.kofi.actionLabel}
            </Button>
          }
        />
      </section>

      <section
        aria-labelledby={supportersHeadingId}
        className="flex flex-col gap-5"
      >
        <header className="flex flex-col gap-2">
          <SectionHeading id={supportersHeadingId}>
            {copy.supporters.heading}
          </SectionHeading>
          <p className="max-w-2xl text-bpp-body text-bpp-text-2">
            {copy.supporters.intro}
          </p>
        </header>

        <SupportersBody
          copy={copy.supporters}
          isLoading={isLoading}
          isError={isError}
          ordered={orderedSupporters}
        />

        <p className="text-sm text-bpp-text-3">{copy.supporters.unnamedNote}</p>
      </section>

      {wechatOpen ? (
        <Dialog onClose={() => setWechatOpen(false)} labelledBy={wechatTitleId}>
          <DialogCard>
            <DialogHeader
              titleId={wechatTitleId}
              title={copy.wechat.modalTitle}
              subtitle={copy.wechat.modalSubtitle}
              onClose={() => setWechatOpen(false)}
              closeLabel={copy.closeLabel}
            />
            <DialogBody>
              <div className="flex justify-center">
                <div
                  className="flex size-56 items-center justify-center rounded-bpp-panel bg-white p-3"
                  dangerouslySetInnerHTML={{ __html: wechatPayQrSvg }}
                  aria-label={copy.wechat.qrAriaLabel}
                  role="img"
                />
              </div>
              <p>{copy.wechat.modalHint}</p>
            </DialogBody>
          </DialogCard>
        </Dialog>
      ) : null}
    </InfoPageShell>
  );
}
