import { getSiteCopy } from '../../content/site-copy';
import {
  navigationPage,
  type Locale,
  type PrimaryNavigationPage,
  type ResolvedSpaLocation,
  type SecondaryNavigationPage
} from '../../app/router';
import { pageContainerClassName } from './page-container';

type SiteHeaderProps = {
  location: ResolvedSpaLocation;
};

const LOCALE_OPTIONS: Array<{ code: Locale; label: string }> = [
  { code: 'en', label: 'EN' },
  { code: 'zh', label: '中' }
];

export default function SiteHeader({ location }: SiteHeaderProps) {
  const { locale } = location;
  const copy = getSiteCopy(locale);
  const commonCopy = copy.common;

  return (
    <header
      aria-label={commonCopy.brand.name}
      className="sticky top-0 z-30 border-b border-bpp-line bg-bpp-sidebar"
    >
      <div
        className={`${pageContainerClassName('wide')} flex flex-wrap items-center gap-x-6 gap-y-2 py-2.5`}
      >
        <a
          href={location.navigation.homeHref}
          aria-label={commonCopy.homeAriaLabel}
          className="order-1 flex w-fit items-center gap-2.5 rounded-bpp-control text-bpp-text-1 no-underline"
        >
          <img
            src="/bazaarplusplus-icon.webp"
            alt=""
            width={28}
            height={28}
            className="size-7 object-contain"
            decoding="sync"
            fetchPriority="high"
          />
          <span className="text-bpp-body font-semibold">
            {commonCopy.brand.name}
          </span>
        </a>

        <nav
          aria-label={commonCopy.primaryNavAriaLabel}
          className="order-3 -mx-1 flex w-full min-w-0 items-center gap-0.5 overflow-x-auto sm:order-2 sm:mx-0 sm:w-auto sm:flex-1"
        >
          {location.navigation.items.map((item) => {
            const active = item.page === navigationPage(location.route.page);
            const label =
              item.group === 'primary'
                ? copy.primaryNav[item.page as PrimaryNavigationPage]
                : copy.secondaryNav[item.page as SecondaryNavigationPage];
            return (
              <a
                key={item.page}
                href={item.href}
                aria-current={active ? 'page' : undefined}
                className={`inline-flex h-9 shrink-0 items-center rounded-bpp-control px-2 text-bpp-body font-medium no-underline transition-colors duration-(--bpp-t-fast) sm:px-3 ${
                  active
                    ? 'bg-bpp-selected text-bpp-text-1'
                    : 'text-bpp-text-2 hover:bg-bpp-hover hover:text-bpp-text-1'
                }`}
              >
                {label}
              </a>
            );
          })}
        </nav>

        <div
          role="group"
          aria-label={commonCopy.languageLabel}
          className="order-2 ml-auto inline-flex items-center gap-0.5 rounded-bpp-control border border-bpp-line bg-bpp-canvas p-0.5 text-sm font-medium sm:order-3 sm:ml-0"
        >
          {LOCALE_OPTIONS.map((option) => {
            const active = option.code === locale;
            if (active) {
              return (
                <span
                  key={option.code}
                  aria-current="true"
                  className="flex h-(--bpp-control-sm) items-center rounded-bpp-inner bg-bpp-selected px-3 text-bpp-text-1"
                >
                  {option.label}
                </span>
              );
            }
            return (
              <a
                key={option.code}
                href={location.navigation.localeHrefs[option.code]}
                hrefLang={option.code}
                className="flex h-(--bpp-control-sm) items-center rounded-bpp-inner px-3 text-bpp-text-2 no-underline transition-colors duration-(--bpp-t-fast) hover:text-bpp-text-1"
              >
                {option.label}
              </a>
            );
          })}
        </div>
      </div>
    </header>
  );
}
