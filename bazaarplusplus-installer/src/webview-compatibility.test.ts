import { expect, it } from 'vite-plus/test';
import { unsupportedWebViewFiles } from '../../packages/ui/tools/webview-compatibility';

it('keeps installer sources free of unsupported WebView2 methods', () => {
  expect(unsupportedWebViewFiles(import.meta.dirname)).toEqual([]);
});
