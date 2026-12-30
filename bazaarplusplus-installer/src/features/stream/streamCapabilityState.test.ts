import { describe, expect, it, vi } from 'vite-plus/test';
import { formatMessage } from '../../i18n/messages';
import {
  defaultCropSettings,
  idleStreamStatus
} from '../../api/previewDefaults';
import type {
  StreamOverlayCropSettingsPayload,
  StreamServiceStatus
} from '../../types/backend';
import {
  createStreamWorkflow,
  type StreamCommandPort,
  type StreamScheduler
} from './streamWorkflow';
import { presentStreamSnapshot } from './streamPresentation';
import { presentStreamProblem } from './streamProblems';

function runningStatus(
  overrides: Partial<StreamServiceStatus> = {}
): StreamServiceStatus {
  return {
    ...idleStreamStatus,
    running: true,
    port: 17654,
    overlay_url: 'http://127.0.0.1:17654/overlay',
    settings_url: 'http://127.0.0.1:17654/settings',
    db: { found: true },
    ...overrides
  };
}

function deferred<T>() {
  let resolve!: (value: T) => void;
  let reject!: (error: unknown) => void;
  const promise = new Promise<T>((resolvePromise, rejectPromise) => {
    resolve = resolvePromise;
    reject = rejectPromise;
  });
  return { promise, resolve, reject };
}

class FakeScheduler implements StreamScheduler {
  private nextId = 1;
  readonly intervals = new Map<number, () => void>();
  readonly timeouts = new Map<number, () => void>();

  setInterval(callback: () => void) {
    const id = this.nextId++;
    this.intervals.set(id, callback);
    return id;
  }

  clearInterval(handle: unknown) {
    this.intervals.delete(handle as number);
  }

  setTimeout(callback: () => void) {
    const id = this.nextId++;
    this.timeouts.set(id, callback);
    return id;
  }

  clearTimeout(handle: unknown) {
    this.timeouts.delete(handle as number);
  }

  fireIntervals() {
    for (const callback of Array.from(this.intervals.values())) callback();
  }
}

function commands(
  overrides: Partial<StreamCommandPort> = {}
): StreamCommandPort {
  return {
    ensureStreamSession: vi.fn().mockResolvedValue(runningStatus()),
    getStreamStatus: vi.fn().mockResolvedValue(runningStatus()),
    restartStreamSession: vi.fn().mockResolvedValue(runningStatus()),
    setStreamWindow: vi.fn().mockResolvedValue(runningStatus()),
    getOverlaySettings: vi.fn().mockResolvedValue(defaultCropSettings),
    applyOverlayCropCode: vi.fn().mockResolvedValue(defaultCropSettings),
    saveOverlayDisplayMode: vi.fn().mockResolvedValue(defaultCropSettings),
    saveOverlayVersion: vi.fn().mockResolvedValue(defaultCropSettings),
    saveOverlayV2Settings: vi.fn().mockResolvedValue(defaultCropSettings),
    resetOverlayCrop: vi.fn().mockResolvedValue(defaultCropSettings),
    ...overrides
  };
}

function setup(commandOverrides: Partial<StreamCommandPort> = {}) {
  const scheduler = new FakeScheduler();
  const commandPort = commands(commandOverrides);
  const workflow = createStreamWorkflow({
    commands: commandPort,
    scheduler,
    clipboard: { writeText: vi.fn().mockResolvedValue(undefined) },
    opener: { open: vi.fn().mockResolvedValue(undefined) },
    currentLocale: () => 'zh'
  });
  return { workflow, scheduler, commands: commandPort };
}

async function flush() {
  await Promise.resolve();
  await Promise.resolve();
}

describe('Stream capability state', () => {
  it('publishes crop availability while service initialization is still loading', async () => {
    const status = deferred<StreamServiceStatus>();
    const { workflow } = setup({ ensureStreamSession: () => status.promise });

    const start = workflow.start();
    await flush();

    expect(workflow.getSnapshot().service.phase).toBe('loading');
    expect(workflow.getSnapshot().crop.canEdit).toBe(true);

    status.resolve(runningStatus());
    await start;
  });

  it('keeps service and window controls usable when crop configuration degrades', async () => {
    const { workflow } = setup({
      getOverlaySettings: vi
        .fn()
        .mockRejectedValue(new Error('crop unavailable'))
    });

    await workflow.start();
    const snapshot = workflow.getSnapshot();

    expect(snapshot.service.phase).toBe('available');
    expect(snapshot.crop.problem).toMatchObject({
      code: 'stream_crop_failed',
      diagnostic: 'crop unavailable'
    });
    expect(snapshot.service.canRestart).toBe(true);
    expect(snapshot.window.canMoveMoreHistory).toBe(true);
    expect(snapshot.crop.canEdit).toBe(true);
  });

  it('marks failed polling as stale without claiming the last running value is authoritative', async () => {
    const getStreamStatus = vi
      .fn()
      .mockRejectedValue(new Error('poll unavailable'));
    const { workflow, scheduler } = setup({ getStreamStatus });
    await workflow.start();

    for (let attempt = 0; attempt < 3; attempt += 1) {
      scheduler.fireIntervals();
      await flush();
    }

    const stale = workflow.getSnapshot();
    expect(stale.service.status?.running).toBe(true);
    expect(stale.polling).toMatchObject({
      freshness: 'stale',
      problem: { code: 'stream_poll_failed' }
    });
    expect(stale.crop.canEdit).toBe(true);

    const zh = presentStreamSnapshot(stale, (key, params) =>
      formatMessage('zh', key, params)
    );
    expect(zh.status.label).toBe(formatMessage('zh', 'streamStatusStale'));
    expect(zh.status.detail).not.toBe(
      formatMessage('zh', 'streamPortDetail', { port: 17654 })
    );

    getStreamStatus.mockResolvedValueOnce(
      runningStatus({ active_window_offset: 1 })
    );
    expect(await workflow.intents.retryStatus()).toBe(true);
    expect(workflow.getSnapshot().polling).toMatchObject({
      freshness: 'fresh',
      problem: null
    });
  });

  it('scopes action failures and operation gates to their capabilities', async () => {
    const pendingCrop = deferred<StreamOverlayCropSettingsPayload>();
    const { workflow } = setup({
      applyOverlayCropCode: () => pendingCrop.promise,
      setStreamWindow: vi.fn().mockRejectedValue(new Error('window failed'))
    });
    await workflow.start();

    const cropAction = workflow.intents.submitCropCode();
    expect(workflow.getSnapshot().crop.canEdit).toBe(false);
    expect(workflow.getSnapshot().service.canRestart).toBe(true);
    expect(workflow.getSnapshot().window.canMoveMoreHistory).toBe(true);

    pendingCrop.reject(new Error('crop failed'));
    expect(await cropAction).toBe(false);
    expect(workflow.getSnapshot().crop.problem?.code).toBe(
      'stream_crop_failed'
    );

    expect(await workflow.intents.moveWindow(1)).toBe(false);
    expect(workflow.getSnapshot().window.problem).toMatchObject({
      code: 'stream_window_failed',
      diagnostic: 'window failed'
    });
    expect(workflow.getSnapshot().crop.canEdit).toBe(true);
    expect(workflow.getSnapshot().service.problem).toBeNull();
  });
});

it.each([
  [
    'stream_service_failed',
    'start',
    '直播服务未能启动。请确认端口 17654 可用后重试。',
    'The stream service could not start. Make sure port 17654 is available, then retry.'
  ],
  [
    'stream_service_failed',
    'restart',
    '直播服务重启失败。请确认端口 17654 可用后重试。',
    'The stream service could not restart. Make sure port 17654 is available, then retry.'
  ],
  [
    'stream_crop_failed',
    'load',
    '无法加载叠加层配置；其他直播控制仍可使用，请重新加载。',
    'Overlay configuration could not be loaded. Other stream controls remain available; reload it.'
  ],
  [
    'stream_crop_failed',
    'apply_code',
    '无法保存叠加层配置；请检查裁切代码并重试。',
    'Overlay configuration could not be saved. Check the crop code and retry.'
  ],
  [
    'stream_open_failed',
    'open_settings',
    '无法打开叠加层校准页，请重试。',
    'The overlay calibration page could not be opened. Retry.'
  ],
  [
    'stream_open_failed',
    'open_overlay',
    '无法打开叠加层预览，请重试。',
    'The overlay preview could not be opened. Retry.'
  ],
  [
    'stream_poll_failed',
    'poll_status',
    '暂时无法确认直播服务的最新状态；上次状态已标记为过期，请重新获取。',
    'The latest stream service status could not be confirmed. The previous value is marked stale; refresh it.'
  ],
  [
    'stream_window_failed',
    'set_window',
    '无法调整展示窗口，请重试。',
    'The display window could not be changed. Retry.'
  ],
  [
    'stream_copy_failed',
    'copy_obs_url',
    '复制失败，请手动选择文本复制',
    'Copy failed. Select the text and copy manually.'
  ],
  [
    'stream_unexpected',
    'unknown',
    '处理直播功能时发生意外错误，请重试。',
    'Something unexpected happened while handling Stream. Try again.'
  ]
] as const)('%s presents the %s recovery action', (code, operation, zh, en) => {
  const problem = { code, params: { operation }, diagnostic: 'native detail' };
  expect(
    presentStreamProblem(problem, (key, params) =>
      formatMessage('zh', key, params)
    )
  ).toBe(zh);
  expect(
    presentStreamProblem(problem, (key, params) =>
      formatMessage('en', key, params)
    )
  ).toBe(en);
});
