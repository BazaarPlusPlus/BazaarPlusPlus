declare const __FRONTEND_VERSION__: string;

interface Window {
  __BPP_BOOTED__: boolean;
  __BPP_RESTORE_ROUTE__?: string;
  __BPP_SKIP_STARTUP_UPDATE_CHECK__?: boolean;
  __BPP_SHOW_RECOVERY__: (
    root: HTMLElement,
    error: unknown,
    locale: string,
    version: string
  ) => void;
}
