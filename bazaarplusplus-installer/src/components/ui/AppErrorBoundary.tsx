import { Component, type ReactNode } from 'react';
import { resolveInitialLocale } from '../../i18n/messages';

type State = { failure: { error: unknown } | null };

export class AppErrorBoundary extends Component<
  { children: ReactNode },
  State
> {
  override state: State = { failure: null };

  static getDerivedStateFromError(error: unknown): State {
    return { failure: { error } };
  }

  override render() {
    const { failure } = this.state;
    if (!failure) return this.props.children;

    return (
      <div
        ref={(root) => {
          if (!root) return;
          window.__BPP_SHOW_RECOVERY__(
            root,
            failure.error,
            window.__BPP_BOOTED__
              ? document.documentElement.lang
              : resolveInitialLocale(),
            __FRONTEND_VERSION__
          );
        }}
      />
    );
  }
}
