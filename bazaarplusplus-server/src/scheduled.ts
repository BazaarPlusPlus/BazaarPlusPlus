import type { Env } from './env';
import {
  pruneExpiredAuthState,
  pruneExpiredBundles,
  pruneExpiredReviews
} from './modules/d1-retention';
import {
  WORKFLOW_DISPATCHES,
  dispatchWorkflow
} from './modules/workflow-dispatch';

export async function scheduled(
  controller: ScheduledController,
  env: Env
): Promise<void> {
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
  await pruneExpiredBundles(env.DB, controller.scheduledTime);
  await pruneExpiredAuthState(env.DB, controller.scheduledTime);
  await pruneExpiredReviews(env.REVIEWS_DB, controller.scheduledTime);
}
