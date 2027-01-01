import { expect, test, vi } from 'vitest';

import { readBoundedText } from '../../src/http/bounded-text';

test('decodes split UTF-8 characters at the exact byte limit', async () => {
  const stream = new ReadableStream({
    start(controller) {
      controller.enqueue(new Uint8Array([65, 0xe4]));
      controller.enqueue(new Uint8Array([0xb8, 0xad, 0xf0, 0x9f]));
      controller.enqueue(new Uint8Array([0x98, 0x80]));
      controller.close();
    }
  });
  expect(await readBoundedText(new Response(stream), 8)).toBe('A中😀');
  expect(stream.locked).toBe(false);
});

test.each([true, false])(
  'cancels one byte over the limit (declared %s)',
  async (declared) => {
    const cancel = vi.fn();
    const pull = vi.fn((controller: ReadableByteStreamController) => {
      controller.enqueue(new TextEncoder().encode('中'));
    });
    const stream = new ReadableStream({ type: 'bytes', pull, cancel });
    const response = new Response(stream);
    if (declared) response.headers.set('Content-Length', '6');
    expect(await readBoundedText(response, 5)).toBeNull();
    expect(pull).toHaveBeenCalledTimes(declared ? 0 : 2);
    expect(cancel).toHaveBeenCalledOnce();
    expect(stream.locked).toBe(false);
  }
);

test('reads a small body with a limit too large to allocate', async () => {
  expect(
    await readBoundedText(new Response('tiny'), Number.MAX_SAFE_INTEGER)
  ).toBe('tiny');
});

test('handles absent and empty bodies', async () => {
  expect(await readBoundedText(new Response(null), 0)).toBe('');
  expect(await readBoundedText(new Response(''), 0)).toBe('');
});

test('flushes an incomplete final UTF-8 sequence', async () => {
  expect(
    await readBoundedText(new Response(new Uint8Array([65, 0xc2])), 2)
  ).toBe('A�');
});
