import { applyD1Migrations, env } from 'cloudflare:test';

await applyD1Migrations(env.DB, env.TEST_MIGRATIONS);
await applyD1Migrations(env.REVIEWS_DB, env.REVIEWS_TEST_MIGRATIONS);
