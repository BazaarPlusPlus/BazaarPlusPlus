declare const __FRONTEND_VERSION__: string;

interface TrayRestoreState {
  route: string;
  historySearch: string | null;
  skipStartupUpdateCheck: boolean;
  installedUpdateVersion: string | null;
  streamReadOnlyOnMount: boolean;
}

interface Window {
  __BPP_BOOTED__: boolean;
  __BPP_WINDOW_GENERATION__?: number;
  __BPP_RESTORE_STATE__?: TrayRestoreState;
  __BPP_SHOW_RECOVERY__: (
    root: HTMLElement,
    error: unknown,
    locale: string,
    version: string
  ) => void;
}
