// @vitest-environment jsdom
import { act, StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { expect, it, vi } from 'vite-plus/test';
import {
  ModalCoordinatorProvider,
  ModalSource
} from '../../components/ui/ModalCoordinator';
import { LocaleProvider } from '../../i18n/LocaleProvider';
import { LOCALE_STORAGE_KEY } from '../../i18n/messages';
import { AnnouncementNoticeBanner } from './AnnouncementNoticeBanner';
import { AnnouncementsProvider } from './AnnouncementsProvider';
import { ChangelogSection } from './ChangelogSection';
import { WhatsNewModal } from './WhatsNewModal';

vi.mock('../../api/runtime', () => ({ hasTauriRuntime: () => true }));
vi.mock('../about/AppBootstrapProvider', () => ({
  useAppBootstrap: () => ({
    resource: { phase: 'authoritative', data: { app_version: '6.11.3' } }
  })
}));
vi.mock('../../api/commandClient', () => ({
  commandClient: { setAppLocale: async () => undefined }
}));

it('waits behind a confirmation, remembers both dismissals and keeps history available', async () => {
  const platforms = ['macos', 'windows'];
  const fetcher = vi.fn(async () =>
    Response.json({
      schemaVersion: 1,
      updatedAt: '2027-01-02T01:00:00Z',
      notices: [
        {
          id: 'maintenance',
          platforms,
          severity: 'warn',
          dismissible: true,
          title: { zh: '维护', en: 'Maintenance' },
          body: { zh: '稍后', en: 'Later' }
        }
      ],
      releases: [
        {
          version: '6.11.3',
          publishedAt: '2027-01-02',
          platforms,
          headline: null,
          sections: { fixed: [{ zh: '登录', en: 'Login' }] }
        }
      ]
    })
  );
  for (const method of ['showModal', 'close']) {
    Object.defineProperty(HTMLDialogElement.prototype, method, {
      configurable: true,
      value: function (this: HTMLDialogElement) {
        this.open = method === 'showModal';
      }
    });
  }
  vi.stubEnv('MODE', 'production');
  vi.stubGlobal('fetch', fetcher);
  vi.stubGlobal('IS_REACT_ACT_ENVIRONMENT', true);
  localStorage.setItem(LOCALE_STORAGE_KEY, 'en');
  const container = document.createElement('div');
  document.body.append(container);
  const root = createRoot(container);
  const render = (confirm: boolean) =>
    act(async () =>
      root.render(
        <StrictMode>
          <LocaleProvider>
            <ModalCoordinatorProvider>
              <AnnouncementsProvider>
                <AnnouncementNoticeBanner />
                <ChangelogSection />
                <ModalSource
                  id="test"
                  priority="confirmation"
                  open={confirm}
                  dismissalPolicy="dismissible"
                >
                  Confirm
                </ModalSource>
                <WhatsNewModal />
              </AnnouncementsProvider>
            </ModalCoordinatorProvider>
          </LocaleProvider>
        </StrictMode>
      )
    );
  try {
    await render(true);
    expect(fetcher).toHaveBeenCalledTimes(1);
    expect(container.textContent).toContain('Maintenance');
    expect(container.textContent).toContain('Confirm');
    expect(document.querySelector('#whats-new-title')).toBeNull();
    expect(localStorage.getItem('lastSeenReleaseVersion')).toBeNull();
    await render(false);
    expect(container.querySelector('article strong')).toBeNull();
    expect(document.querySelector('dialog li')?.textContent).toBe('Login');
    expect(document.querySelector('#whats-new-title')?.textContent).toContain(
      '6.11.3'
    );
    await act(async () =>
      document.querySelector<HTMLButtonElement>('dialog button')?.click()
    );
    expect(localStorage.getItem('lastSeenReleaseVersion')).toBe('6.11.3');
    await act(async () => container.querySelector('button')?.click());
    expect(localStorage.getItem('dismissedNoticeIds')).toBe('["maintenance"]');
    await act(async () => root.render(null));
    await render(false);
    expect(container.textContent).not.toContain('Maintenance');
    expect(document.querySelector('#whats-new-title')).toBeNull();
    expect(container.querySelector('details')?.textContent).toContain('Login');
  } finally {
    await act(async () => root.unmount());
    container.remove();
    Reflect.deleteProperty(HTMLDialogElement.prototype, 'showModal');
    Reflect.deleteProperty(HTMLDialogElement.prototype, 'close');
    localStorage.clear();
    vi.unstubAllGlobals();
    vi.unstubAllEnvs();
  }
});
