// @vitest-environment jsdom

import { expect, test, vi } from 'vite-plus/test';

test('ten-win badges follow final prestige even when only prestige changes', async () => {
  document.body.innerHTML =
    '<main id="overlay-root"><div id="overlay-list"></div></main>';
  const run = {
    id: 'run',
    strip_url: '/strip',
    wins: 10,
    battle_count: 12,
    prestige: null
  };
  const records = [
    run,
    { ...run, battle_count: 10, prestige: 19 },
    { ...run, prestige: 21 },
    { ...run, wins: 9, prestige: 20 }
  ];
  vi.stubGlobal('fetch', async (url) =>
    Response.json(String(url).includes('crop-config') ? {} : records)
  );
  vi.stubGlobal(
    'ResizeObserver',
    class {
      observe() {}
      disconnect() {}
    }
  );
  const timer = vi.spyOn(window, 'setInterval').mockImplementation(() => 0);
  try {
    await import('./overlay.js');
    const list = document.getElementById('overlay-list');
    const badges = () =>
      Array.from(list.querySelectorAll('.score-tile img'), (img) =>
        img.getAttribute('src')?.split('/').pop()
      );
    await vi.waitFor(() =>
      expect(badges()).toEqual([
        'wins-10-gld.svg',
        'wins-10-gld.svg',
        'wins-10-dia.svg',
        'wins-9-slv.svg'
      ])
    );
    run.prestige = 20;
    await timer.mock.calls[0][0]();
    expect(badges()[0]).toBe('wins-10-dia.svg');
  } finally {
    timer.mockRestore();
    vi.unstubAllGlobals();
  }
});
