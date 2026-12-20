import { afterEach, expect, test, vi } from 'vitest';
import { clearDataCache, names } from '../src/data';

const signal = () => new AbortController().signal;

afterEach(() => {
  clearDataCache();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

test('cached CDN JSON is reused for five minutes and then expires', async () => {
  const fetchImpl = vi.fn(async () =>
    Response.json({ heroes: {}, names: { item: '物品' } })
  );
  vi.stubGlobal('fetch', fetchImpl);
  vi.spyOn(Date, 'now').mockReturnValue(0);

  await expect(names(signal())).resolves.toMatchObject({
    names: { item: '物品' }
  });
  await names(signal());
  expect(fetchImpl).toHaveBeenCalledTimes(1);

  vi.mocked(Date.now).mockReturnValue(5 * 60 * 1000);
  await names(signal());
  expect(fetchImpl).toHaveBeenCalledTimes(2);
});

test('failed CDN JSON responses are never cached', async () => {
  const fetchImpl = vi
    .fn()
    .mockResolvedValue(new Response('unavailable', { status: 503 }));
  vi.stubGlobal('fetch', fetchImpl);

  await expect(names(signal())).rejects.toThrow('Data request failed (503)');
  await expect(names(signal())).rejects.toThrow('Data request failed (503)');
  expect(fetchImpl).toHaveBeenCalledTimes(2);
});

test('JSON parse failures are retried instead of cached', async () => {
  const fetchImpl = vi
    .fn()
    .mockResolvedValueOnce(new Response('{'))
    .mockResolvedValueOnce(Response.json({ heroes: {}, names: {} }));
  vi.stubGlobal('fetch', fetchImpl);

  await expect(names(signal())).rejects.toThrow();
  await expect(names(signal())).resolves.toEqual({ heroes: {}, names: {} });
  expect(fetchImpl).toHaveBeenCalledTimes(2);
});

test('concurrent CDN JSON requests keep independent abort signals', async () => {
  const fetchImpl = vi
    .fn()
    .mockResolvedValueOnce(Response.json({ heroes: {}, names: {} }))
    .mockResolvedValueOnce(Response.json({ heroes: {}, names: {} }));
  vi.stubGlobal('fetch', fetchImpl);

  const first = names(signal());
  const second = names(signal());
  expect(fetchImpl).toHaveBeenCalledTimes(2);
  await expect(Promise.all([first, second])).resolves.toHaveLength(2);
});

test('an aborted caller does not poison a later request', async () => {
  const fetchImpl = vi
    .fn()
    .mockRejectedValueOnce(new DOMException('aborted', 'AbortError'))
    .mockResolvedValueOnce(Response.json({ heroes: {}, names: {} }));
  vi.stubGlobal('fetch', fetchImpl);
  const firstController = new AbortController();
  const first = names(firstController.signal);
  firstController.abort();
  await expect(first).rejects.toMatchObject({ name: 'AbortError' });
  await expect(names(signal())).resolves.toEqual({ heroes: {}, names: {} });
  expect(fetchImpl).toHaveBeenCalledTimes(2);
});
