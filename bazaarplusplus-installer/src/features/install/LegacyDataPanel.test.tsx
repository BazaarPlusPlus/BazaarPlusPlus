// @vitest-environment jsdom

import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import {
  afterEach,
  beforeEach,
  describe,
  expect,
  it,
  vi
} from 'vite-plus/test';
import { LocaleProvider } from '../../i18n/LocaleProvider';
import { LOCALE_STORAGE_KEY } from '../../i18n/messages';
import type { LegacyDataState } from '../../types/backend';
import { LegacyDataPanel } from './LegacyDataPanel';
import { createLegacyDataWorkflow } from './legacyDataWorkflow';

const GAME = '/Games/The Bazaar';
function state(overrides: Partial<LegacyDataState>): LegacyDataState {
  return {
    game_path: GAME,
    roots: [
      {
        name: 'BazaarPlusPlusV6',
        size_bytes: 4096,
        file_count: 3,
        hard_linked_file_count: 0,
        unreadable_entry_count: 0
      }
    ],
    installed_mod_data_root: 'current',
    ...overrides
  };
}

let container: HTMLDivElement;
let root: Root;

beforeEach(() => {
  vi.stubGlobal('IS_REACT_ACT_ENVIRONMENT', true);
  localStorage.setItem(LOCALE_STORAGE_KEY, 'zh');
  container = document.createElement('div');
  document.body.append(container);
  root = createRoot(container);
});

afterEach(async () => {
  await act(async () => root.unmount());
  container.remove();
  vi.unstubAllGlobals();
});

async function show(data: LegacyDataState | Error, modInstalled = true) {
  const getLegacyDataState = vi.fn(async () => {
    if (data instanceof Error) throw data;
    return data;
  });
  const workflow = createLegacyDataWorkflow({
    commands: { getLegacyDataState, deleteLegacyRoot: vi.fn() }
  });
  const render = () =>
    act(async () =>
      root.render(
        <LocaleProvider>
          <LegacyDataPanel
            snapshot={workflow.getSnapshot()}
            workflow={workflow}
            modInstalled={modInstalled}
            gamePath={GAME}
          />
        </LocaleProvider>
      )
    );
  await workflow.load(GAME);
  await render();
  return { workflow, render, getLegacyDataState };
}

describe('legacy data panel', () => {
  it('retries a failed load for the selected game', async () => {
    const { getLegacyDataState } = await show(new Error('cannot read roots'));
    const button = container.querySelector<HTMLButtonElement>(
      '[role="alert"] button'
    )!;
    expect(button.textContent).toBe('重试');
    await act(async () => button.click());
    expect(getLegacyDataState).toHaveBeenCalledTimes(2);
    expect(getLegacyDataState).toHaveBeenLastCalledWith(GAME);
  });
  it.each([true, false])(
    'reinstall warning with no roots and modInstalled=%s',
    async (installed) => {
      await show(
        state({ roots: [], installed_mod_data_root: 'reinstall_required' }),
        installed
      );
      if (installed)
        expect(
          container.querySelector('[role="status"]')?.textContent
        ).toContain('请重新安装，让它改用 BazaarPlusPlusV7。');
      else expect(container.childElementCount).toBe(0);
      expect(container.querySelector('button')).toBeNull();
    }
  );
  it('shows shared files and unreadable entries separately', async () => {
    const data = state({});
    data.roots[0].hard_linked_file_count = 2;
    data.roots[0].unreadable_entry_count = 7;
    await show(data);
    expect(container.textContent).toContain(
      '其中 2 个文件与其他位置共用磁盘空间'
    );
    expect(container.textContent).toContain(
      '有 7 个项目无法读取，未计入大小。'
    );
  });
  it('requests deletion once and disables the action during confirmation', async () => {
    const { workflow, render } = await show(state({}));
    const request = vi.spyOn(workflow, 'requestDelete');
    const button = () =>
      container.querySelector<HTMLButtonElement>(
        'button[aria-label="删除 BazaarPlusPlusV6"]'
      )!;
    expect(container.textContent).not.toContain('请重新安装');
    expect(container.textContent).not.toContain('共用磁盘空间');
    expect(container.textContent).not.toContain('无法读取');
    expect(button().disabled).toBe(false);
    button().click();
    expect(request).toHaveBeenCalledWith('BazaarPlusPlusV6');
    await render();
    expect(button().disabled).toBe(true);
    button().click();
    expect(request).toHaveBeenCalledOnce();
  });
});
