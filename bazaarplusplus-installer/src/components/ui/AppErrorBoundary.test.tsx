// @vitest-environment jsdom

import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { runInNewContext } from 'node:vm';
import { act, useEffect } from 'react';
import { createRoot } from 'react-dom/client';
import { afterEach, expect, it, vi } from 'vite-plus/test';
import { LocaleProvider } from '../../i18n/LocaleProvider';
import { LOCALE_STORAGE_KEY } from '../../i18n/messages';
import { AppErrorBoundary } from './AppErrorBoundary';

const html = readFileSync(
  resolve(import.meta.dirname, '../../../index.html'),
  'utf8'
);
const [guard, entry] = new DOMParser().parseFromString(
  html,
  'text/html'
).scripts;

function bootstrap(language = 'en-US') {
  // Isolate the guard's window listeners from Vitest and the other tests.
  const frame = document.createElement('iframe');
  document.body.append(frame);
  const target = frame.contentWindow!;
  const doc = target.document;
  const root = document.createElement('div');
  root.id = 'root';
  doc.body.append(root);
  const invoke = vi.fn().mockResolvedValue(undefined);
  const reload = vi.fn();
  const writeText = vi.fn().mockResolvedValue(undefined);
  Object.assign(target, { __TAURI_INTERNALS__: { invoke }, close: vi.fn() });
  runInNewContext(guard.textContent, {
    document: doc,
    window: target,
    navigator: {
      language,
      userAgent: navigator.userAgent,
      clipboard: { writeText }
    },
    location: { reload }
  });
  return { root, target, invoke, reload, writeText };
}

function Broken(): never {
  throw new Error('render failed');
}

afterEach(() => {
  document.body.replaceChildren();
  document.documentElement.lang = '';
  window.localStorage.removeItem(LOCALE_STORAGE_KEY);
  vi.unstubAllGlobals();
});

it('installs the classic guard before the module and handles a load error before the root exists', () => {
  expect(guard.type).toBe('');
  expect(entry.type).toBe('module');
  const { root, target } = bootstrap();
  const doc = target.document;
  root.remove();
  const moduleScript = doc.createElement('script');
  moduleScript.src = entry.src;
  moduleScript.type = 'module';
  doc.head.append(moduleScript);
  moduleScript.dispatchEvent(new Event('error'));
  target.dispatchEvent(new ErrorEvent('error', { message: 'later error' }));
  doc.body.append(root);
  doc.dispatchEvent(new Event('DOMContentLoaded'));
  expect(root.querySelector('textarea')?.value).toContain(entry.src);
});

it('preserves the message with a WebKit stack containing only frames', () => {
  const { root, target } = bootstrap();
  const error = new TypeError('invalid tier');
  error.stack = 'load@main.js:1:2';
  target.dispatchEvent(new ErrorEvent('error', { error }));
  expect(root.querySelector('textarea')?.value).toContain(
    'TypeError: invalid tier\nload@main.js:1:2'
  );
});

it('shows a safe, actionable panel for a module evaluation failure', async () => {
  const { root, target, invoke, reload, writeText } = bootstrap();
  expect(root.childNodes).toHaveLength(0);
  const error = new TypeError('<img src=x> unsupported method');
  target.dispatchEvent(new ErrorEvent('error', { error }));
  expect(root.querySelector('img')).toBeNull();
  expect(root.querySelector('[data-tauri-drag-region]')).not.toBeNull();
  expect(root.textContent).toContain('Microsoft Edge WebView2');
  const log = root.querySelector('textarea')!;
  expect(log.value).toContain(error.stack);
  expect(log.value).toContain(navigator.userAgent);
  expect(log.value).toContain('BazaarPlusPlus Installer');
  const [close, copy, retry] = root.querySelectorAll('button');
  close.click();
  expect(invoke).toHaveBeenCalledWith('plugin:window|close', { label: 'main' });
  copy.click();
  await Promise.resolve();
  expect(writeText).toHaveBeenCalledWith(log.value);
  retry.click();
  expect(reload).toHaveBeenCalledOnce();
});

it('handles rejections in Chinese with clipboard and window fallbacks', async () => {
  const { root, target, invoke, writeText } = bootstrap('zh-CN');
  invoke.mockRejectedValue(new Error('no bridge'));
  writeText.mockRejectedValue(new Error('denied'));
  target.dispatchEvent(
    Object.assign(new Event('unhandledrejection'), { reason: 'failed' })
  );
  const [close, copy] = root.querySelectorAll('button');
  expect(copy.textContent).toBe('复制诊断信息');
  close.click();
  copy.click();
  await Promise.resolve();
  expect(target.close).toHaveBeenCalledOnce();
  const log = root.querySelector('textarea')!;
  expect(log.value).toContain('failed');
  expect(log.selectionEnd - log.selectionStart).toBe(log.value.length);
});

function BrokenEffect() {
  useEffect(() => {
    throw new Error('mount effect failed');
  }, []);
  return null;
}

it.each([
  { Child: Broken, message: 'render failed', booted: false },
  { Child: BrokenEffect, message: 'mount effect failed', booted: true }
])(
  'keeps the English React diagnostic when $message',
  async ({ Child, message, booted }) => {
    const { target, root } = bootstrap('zh-CN');
    vi.stubGlobal('IS_REACT_ACT_ENVIRONMENT', true);
    vi.stubGlobal('__BPP_SHOW_RECOVERY__', target.__BPP_SHOW_RECOVERY__);
    vi.stubGlobal('__BPP_BOOTED__', booted);
    document.documentElement.lang = 'zh-CN';
    window.localStorage.setItem(LOCALE_STORAGE_KEY, 'en');
    const app = createRoot(root, { onCaughtError: vi.fn() });
    await act(async () =>
      app.render(
        <AppErrorBoundary>
          <LocaleProvider>
            <Child />
          </LocaleProvider>
        </AppErrorBoundary>
      )
    );
    target.dispatchEvent(
      new ErrorEvent('error', { message: 'secondary failure' })
    );
    expect(root.textContent).toContain('Reload');
    expect(root.querySelector('textarea')?.value).toContain(message);
    expect(root.querySelector('textarea')?.value).toContain(
      __FRONTEND_VERSION__
    );
    await act(async () => app.unmount());
  }
);

it('leaves the mounted shell alone and handles later render failures in its language', async () => {
  const { target, root } = bootstrap();
  vi.stubGlobal('IS_REACT_ACT_ENVIRONMENT', true);
  vi.stubGlobal('__BPP_SHOW_RECOVERY__', target.__BPP_SHOW_RECOVERY__);
  vi.stubGlobal('__BPP_BOOTED__', true);
  document.documentElement.lang = 'zh-CN';
  const app = createRoot(root, { onCaughtError: vi.fn() });
  await act(async () => app.render(<AppErrorBoundary>Ready</AppErrorBoundary>));
  target.__BPP_BOOTED__ = true;
  target.dispatchEvent(new ErrorEvent('error', { message: 'late failure' }));
  expect(root.textContent).toBe('Ready');

  await act(async () =>
    app.render(
      <AppErrorBoundary>
        <Broken />
      </AppErrorBoundary>
    )
  );
  expect(root.textContent).toContain('重新加载');
  expect(root.querySelector('textarea')?.value).toContain('render failed');
  expect(root.querySelector('textarea')?.value).toContain(navigator.userAgent);
  expect(root.querySelector('[data-tauri-drag-region]')).not.toBeNull();
  await act(async () => app.unmount());
});
