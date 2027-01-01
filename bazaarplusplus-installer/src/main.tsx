import { StrictMode, useLayoutEffect } from 'react';
import { createRoot } from 'react-dom/client';
import App from './App';
import { AppErrorBoundary } from './components/ui/AppErrorBoundary';
import { scheduleNotoSansScLoad } from './features/shared/notoSansSc';
import { isWindowsPlatform } from './features/shared/platform';
import {
  registerMainWindowDocument,
  restoreTrayRoute
} from './features/shared/windowActivity';
import { hasTauriRuntime } from './api/runtime';
import { LocaleProvider } from './i18n/LocaleProvider';
import './styles/index.css';

// Platform-dependent chrome (Windows fonts, the macOS overlay title bar's
// traffic-light inset) must be right on the first frame.
const windows = isWindowsPlatform();
document.documentElement.dataset.bppPlatform = windows ? 'windows' : 'macos';
if (!windows && hasTauriRuntime()) {
  document.documentElement.dataset.bppTitlebar = 'overlay';
}
restoreTrayRoute();
void registerMainWindowDocument();

function BootMarker() {
  useLayoutEffect(() => {
    window.__BPP_BOOTED__ = true;
  }, []);
  return null;
}

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <AppErrorBoundary>
      <LocaleProvider>
        <App />
        <BootMarker />
      </LocaleProvider>
    </AppErrorBoundary>
  </StrictMode>
);

scheduleNotoSansScLoad();
