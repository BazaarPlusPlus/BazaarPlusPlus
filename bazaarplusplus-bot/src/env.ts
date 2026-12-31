export interface AtMessageJob {
  kind?: 'at_message';
  messageId: string;
  groupId: string;
  memberId: string;
  content: string;
  timestamp: number;
}
export interface GroupMembershipJob {
  kind: 'group_add' | 'group_del';
  groupId: string;
  timestamp: number;
}
export type Job = AtMessageJob | GroupMembershipJob;
export interface WebhookEnv {
  QQ_BOT_APP_ID: string;
  QQ_BOT_APP_SECRET: string;
  WEBHOOK_RATE_LIMITER: RateLimit;
  WEBHOOK_CHALLENGE_RATE_LIMITER: RateLimit;
  JOBS: Queue<Job>;
}
export interface Env {
  QQ_BOT_APP_ID: string;
  QQ_BOT_APP_SECRET: string;
  BOT_STATS_TOKEN: string;
  SERVER_ORIGIN: string;
  DB: D1Database;
  BROWSER: Fetcher;
}
