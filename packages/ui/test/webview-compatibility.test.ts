import { resolve } from 'node:path';
import { expect, it } from 'vite-plus/test';
import { unsupportedWebViewFiles } from '../tools/webview-compatibility';

it('keeps UI sources free of unsupported WebView2 methods', () => {
  expect(
    unsupportedWebViewFiles(resolve(import.meta.dirname, '../src'))
  ).toEqual([]);
});
