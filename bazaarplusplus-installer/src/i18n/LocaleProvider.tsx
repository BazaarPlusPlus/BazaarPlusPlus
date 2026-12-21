import {
  createContext,
  use,
  useCallback,
  useEffect,
  useLayoutEffect,
  useMemo,
  useState
} from 'react';
import type { ReactNode } from 'react';
import { commandClient } from '../api/commandClient';
import {
  LOCALE_STORAGE_KEY,
  formatMessage,
  messages,
  resolveInitialLocale,
  type Locale,
  type MessageKey,
  type TranslateParams
} from './messages';

export type Translate = (key: MessageKey, params?: TranslateParams) => string;

export interface I18nController {
  locale: Locale;
  t: Translate;
  toggle: () => void;
}

const I18nContext = createContext<I18nController | null>(null);

export function LocaleProvider({ children }: { children: ReactNode }) {
  const [locale, setLocale] = useState<Locale>(resolveInitialLocale);

  useLayoutEffect(() => {
    document.documentElement.lang = messages[locale].htmlLang;
  }, [locale]);

  useEffect(() => {
    try {
      window.localStorage.setItem(LOCALE_STORAGE_KEY, locale);
    } catch {
      // Keep the current language in memory when storage is unavailable.
    }
    void syncTrayLocale(locale);
  }, [locale]);

  const toggle = useCallback(
    () => setLocale((current) => (current === 'zh' ? 'en' : 'zh')),
    []
  );

  const t = useCallback<Translate>(
    (key, params) => formatMessage(locale, key, params),
    [locale]
  );

  const value = useMemo<I18nController>(
    () => ({ locale, t, toggle }),
    [locale, t, toggle]
  );

  return <I18nContext.Provider value={value}>{children}</I18nContext.Provider>;
}

export function useI18n(): I18nController {
  const controller = use(I18nContext);
  if (!controller) {
    throw new Error('useI18n must be used inside LocaleProvider.');
  }
  return controller;
}

async function syncTrayLocale(locale: Locale) {
  try {
    await commandClient.setAppLocale(locale);
  } catch {
    // Tray sync is best effort so the frontend can switch languages independently.
  }
}
