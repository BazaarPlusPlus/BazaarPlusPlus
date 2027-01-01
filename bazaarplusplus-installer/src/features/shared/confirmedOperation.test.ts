import { describe, expect, it, vi } from 'vite-plus/test';
import {
  createConfirmedOperationController,
  type ConfirmedOperationOutcome
} from './confirmedOperation';

function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>((resolvePromise) => {
    resolve = resolvePromise;
  });
  return { promise, resolve };
}

describe('confirmed operation controller', () => {
  it('keeps a non-cancelable target visible, blocks dismissal and repeated submission, then closes on success', async () => {
    const controller = createConfirmedOperationController<
      { kind: 'cleanup'; scope: 'screenshots' },
      string
    >();
    const completion = deferred<ConfirmedOperationOutcome<string>>();
    const execute = vi.fn(() => completion.promise);

    expect(controller.request({ kind: 'cleanup', scope: 'screenshots' })).toBe(
      true
    );
    const first = controller.run(execute, String);

    expect(controller.getSnapshot()).toMatchObject({
      phase: 'running',
      target: { kind: 'cleanup', scope: 'screenshots' }
    });
    expect(controller.dismiss()).toBe(false);
    await expect(controller.run(execute, String)).resolves.toBe(false);
    expect(execute).toHaveBeenCalledTimes(1);

    completion.resolve({ ok: true });
    await expect(first).resolves.toBe(true);
    expect(controller.getSnapshot()).toBeNull();
  });

  it('keeps target and problem on failure, supports retry, and allows a safe exit', async () => {
    const controller = createConfirmedOperationController<
      { kind: 'delete-video'; battleId: string },
      string
    >();
    controller.request({ kind: 'delete-video', battleId: 'battle-7' });

    await expect(
      controller.run(
        async () => ({ ok: false, problem: 'delete failed' }),
        String
      )
    ).resolves.toBe(false);
    expect(controller.getSnapshot()).toEqual({
      phase: 'failed',
      target: { kind: 'delete-video', battleId: 'battle-7' },
      problem: 'delete failed'
    });

    await expect(
      controller.run(async () => ({ ok: true }), String)
    ).resolves.toBe(true);
    expect(controller.getSnapshot()).toBeNull();

    controller.request({ kind: 'delete-video', battleId: 'battle-8' });
    expect(controller.dismiss()).toBe(true);
    expect(controller.getSnapshot()).toBeNull();
  });

  it('awaits keep-mounted lease before running, aborts on rejection, and releases in finally', async () => {
    const release = vi.fn();
    const acquireKeepMounted = vi
      .fn<() => Promise<(() => void) | null>>()
      .mockResolvedValueOnce(null)
      .mockResolvedValueOnce(release);
    const controller = createConfirmedOperationController<
      { kind: 'uninstall' },
      string
    >({ acquireKeepMounted });
    const execute = vi.fn(async () => ({ ok: true as const }));

    controller.request({ kind: 'uninstall' });
    await expect(controller.run(execute, String)).resolves.toBe(false);
    expect(execute).not.toHaveBeenCalled();
    expect(controller.getSnapshot()).toEqual({
      phase: 'confirming',
      target: { kind: 'uninstall' },
      problem: null
    });

    await expect(controller.run(execute, String)).resolves.toBe(true);
    expect(execute).toHaveBeenCalledOnce();
    expect(release).toHaveBeenCalledOnce();
    expect(controller.getSnapshot()).toBeNull();
  });
});
