import { ChevronDown } from 'lucide-react';
import { useI18n } from '../../i18n/LocaleProvider';
import { resolveText, sections, type Release } from './announcements';
import { useAnnouncements } from './useAnnouncements';

export function ReleaseNotes({ release }: { release: Release }) {
  const { locale, t } = useI18n();
  const headline = release.headline && resolveText(release.headline, locale);
  return (
    <div className="flex flex-col gap-3 bpp-selectable">
      {headline && <strong>{headline}</strong>}
      {sections.map(
        (section) =>
          release.sections[section].length > 0 && (
            <div key={section}>
              <h4 className="bpp-section-title m-0">{t(section)}</h4>
              <ul className="mt-1 list-disc pl-5">
                {release.sections[section].map((item, index) => (
                  <li key={index}>{resolveText(item, locale)}</li>
                ))}
              </ul>
            </div>
          )
      )}
    </div>
  );
}
export function ChangelogSection() {
  const { t } = useI18n();
  const data = useAnnouncements();
  if (!data?.releases.length) return null;
  return (
    <details className="bpp-panel">
      <summary className="bpp-panel-summary">
        {t('releaseNotes')}
        <ChevronDown size={16} aria-hidden="true" />
      </summary>
      {data.releases.map((release) => (
        <article key={release.version} className="mt-4">
          <h3 className="bpp-section-title mb-2">
            v{release.version} · {release.publishedAt}
          </h3>
          <ReleaseNotes release={release} />
        </article>
      ))}
    </details>
  );
}
