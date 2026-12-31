import type { Env } from './env';
import { dispatchDueGhostNotifications } from './modules/apns-dispatcher';
import {
  pruneExpiredAuthState,
  pruneExpiredBundles,
  pruneExpiredPushState,
  pruneExpiredReviews
} from './modules/d1-retention';
import {
  WORKFLOW_DISPATCHES,
  dispatchWorkflow
} from './modules/workflow-dispatch';

export const PUSH_DISPATCH_CRON = '* * * * *';

export async function scheduled(
  controller: ScheduledController,
  env: Env
): Promise<void> {
  if (controller.cron === PUSH_DISPATCH_CRON) {
    await dispatchDueGhostNotifications(env, controller.scheduledTime);
    return;
  }
  const dispatch = Object.hasOwn(WORKFLOW_DISPATCHES, controller.cron)
    ? WORKFLOW_DISPATCHES[controller.cron]
    : undefined;
  if (dispatch) {
    await dispatchWorkflow(
      env.GITHUB_DISPATCH_TOKEN,
      dispatch,
      controller.scheduledTime
    );
    return;
  }
  // Each pruner logs its own failure. Keep the primary D1 batches sequential.
  const failures: unknown[] = [];
  for (const [prune, db] of [
    [pruneExpiredBundles, env.DB],
    [pruneExpiredAuthState, env.DB],
    [pruneExpiredPushState, env.DB],
    [pruneExpiredReviews, env.REVIEWS_DB]
  ] as const) {
    try {
      await prune(db, controller.scheduledTime);
    } catch (error) {
      failures.push(error);
    }
  }
  if (failures.length) throw failures[0];
}
