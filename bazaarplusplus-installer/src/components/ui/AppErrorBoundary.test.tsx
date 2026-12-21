// @vitest-environment jsdom

import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { runInNewContext } from 'node:vm';
import { act } from 'react';
import { createRoot } from 'react-dom/client';
import { afterEach, expect, it, vi } from 'vite-plus/test';
import { AppErrorBoundary } from './AppErrorBoundary';

const html = readFileSync(
  resolve(import.meta.dirname, '../../../index.html'),
  'utf8'
);
const script = html
  .split('<script type="module"')[0]
  .match(/<script>([\s\S]*?)<\/script>/)![1];

function bootstrap(language = 'en-US') {
  const root = document.createElement('div');
  root.id = 'root';
  document.body.append(root);
  const invoke = vi.fn().mockResolvedValue(undefined);
  const reload = vi.fn();
  const writeText = vi.fn().mockResolvedValue(undefined);
  const target = Object.assign(new EventTarget(), {
    __TAURI_INTERNALS__: { invoke },
    __BPP_BOOTED__: false,
    __BPP_SHOW_RECOVERY__: vi.fn(),
    close: vi.fn()
  });
  runInNewContext(script, {
    document,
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
  vi.unstubAllGlobals();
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
