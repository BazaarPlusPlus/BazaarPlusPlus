import { createDocument } from 'zod-openapi';
import { z } from 'zod';

import catalog from '../../../governance/domain/review-catalog.json';
import { RUN_CONTENT_TYPE } from '../bundle/prefix';
import { ApiErrorResponse, PublicReviewPayload } from './schemas';

const idEnum = (values: readonly string[]) =>
  z.enum(values as [string, ...string[]]);

const titleId = idEnum(catalog.titles).meta({ id: 'ReviewTitleId' });
const badgeId = idEnum(catalog.badges.map(({ id }) => id)).meta({
  id: 'ReviewBadgeId'
});

export const AccountRecordSchema = z
  .strictObject({
    run_id: z.string(),
    hero: z.string().nullable(),
    victories: z.int().nullable(),
    losses: z.int().nullable(),
    prestige: z.int().nullable(),
    final_player_rank: z.string().nullable(),
    final_player_rating: z.int().nullable(),
    final_player_rating_delta: z.int().nullable(),
    final_player_peak_rating: z.int().nullable(),
    ended_at_ms: z.int().nonnegative()
  })
  .meta({ id: 'AccountRecord' });
export type AccountRecord = z.infer<typeof AccountRecordSchema>;

export const WebMeResponseSchema = z
  .strictObject({
    email: z.email(),
    game: z
      .strictObject({
        user_name: z.string().nullable(),
        linked_at_ms: z.int().nonnegative(),
        can_upgrade_sdk: z.boolean()
      })
      .nullable()
  })
  .meta({ id: 'WebMeResponse' });
export type WebMeResponse = z.infer<typeof WebMeResponseSchema>;

export const SignedInResponse = z
  .strictObject({ email: z.email() })
  .meta({ id: 'SignedInResponse' });
export const OkResponse = z
  .strictObject({ ok: z.literal(true) })
  .meta({ id: 'WebOkResponse' });
export const BindCodeResponse = z
  .strictObject({ code: z.string(), expires_at_ms: z.int().nonnegative() })
  .meta({ id: 'BindCodeResponse' });
export const RunsResponse = z
  .strictObject({ runs: z.array(AccountRecordSchema) })
  .meta({ id: 'RunsResponse' });
export const RunResponse = z
  .strictObject({ run: AccountRecordSchema })
  .meta({ id: 'RunResponse' });
export const ReviewShareResponse = z
  .strictObject({ shareId: z.string(), expiresAtMs: z.int().nonnegative() })
  .meta({ id: 'ReviewShareResponse' });

const titleCounts = z.partialRecord(titleId, z.int().positive());
const badgeCounts = z.partialRecord(badgeId, z.int().positive());
export const ReviewAchievementsResponse = z
  .strictObject({
    totalReviewed: z.int().nonnegative(),
    titles: titleCounts,
    badges: badgeCounts
  })
  .meta({
    id: 'ReviewAchievementsResponse',
    description: `Known title IDs include ${catalog.titles.join(', ')}. Known badge IDs include ${catalog.badges.map(({ id }) => id).join(', ')}. Review tags are ${catalog.tags.join(', ')}.`
  });

const turnstileToken = z.string().min(1).max(2048);
const emailBody = z.strictObject({
  email: z.email(),
  turnstile_token: turnstileToken
});
const verificationBody = z.strictObject({
  email: z.email(),
  password: z.string().min(8).max(128),
  code: z.string().regex(/^\d{6}$/)
});
const sessionGuard = z.object({
  expected_email: z.email().optional(),
  expected_linked_at_ms: z.int().nonnegative().nullable().optional()
});

export const WebApiRequestBodies = {
  registerStart: emailBody,
  registerConfirm: verificationBody,
  login: z.strictObject({
    email: z.email(),
    password: z.string().min(1),
    turnstile_token: turnstileToken
  }),
  resetStart: emailBody,
  resetConfirm: verificationBody,
  logout: sessionGuard,
  bindCode: sessionGuard,
  unlink: sessionGuard,
  accountDelete: sessionGuard.extend({ password: z.string().min(1) })
} as const;

const response = (schema: z.ZodType, description: string) => ({
  description,
  content: { 'application/json': { schema } }
});
const errors = {
  '400': response(ApiErrorResponse, 'The request was invalid'),
  '401': response(ApiErrorResponse, 'The session is missing or invalid'),
  '403': response(ApiErrorResponse, 'The request origin is not allowed'),
  '404': response(ApiErrorResponse, 'The resource was not found'),
  '405': response(ApiErrorResponse, 'The HTTP method is not allowed'),
  '409': response(ApiErrorResponse, 'The account state changed'),
  '429': response(ApiErrorResponse, 'The request was rate limited'),
  '500': response(
    ApiErrorResponse,
    'The server could not complete the request'
  ),
  '503': response(ApiErrorResponse, 'A required dependency is unavailable')
} as const;
const jsonOperation = (
  method: 'get' | 'post',
  schema: z.ZodType,
  description: string,
  requestBody?: z.ZodType,
  pathParams?: z.ZodType,
  requestBodyRequired = true
) => ({
  [method]: {
    tags: ['Web Account'],
    summary: description,
    requestParams: pathParams ? { path: pathParams } : undefined,
    requestBody: requestBody
      ? {
          required: requestBodyRequired,
          content: { 'application/json': { schema: requestBody } }
        }
      : undefined,
    responses: { '200': response(schema, description), ...errors }
  }
});

const runReviewResponse = PublicReviewPayload.extend({
  runId: z.string(),
  hero: z.string(),
  storedAtMs: z.int().nonnegative()
}).meta({ id: 'RunReviewResponse' });
export const SharedReviewResponseSchema = PublicReviewPayload.extend({
  shareId: z.string(),
  hero: z.string().nullable(),
  wins: z.int().nullable(),
  losses: z.int().nullable(),
  prestige: z.int().nullable(),
  days: z.int().nullable(),
  storedAtMs: z.int().nonnegative(),
  expiresAtMs: z.int().nonnegative()
}).meta({ id: 'SharedReviewResponse' });

export function buildWebApiOpenApiDocument() {
  return createDocument({
    openapi: '3.1.0',
    info: {
      title: 'BazaarPlusPlus Website Account API',
      version: '1',
      description:
        'The first-party account and Run review API consumed by bazaarplusplus-site.'
    },
    servers: [{ url: 'https://bazaarplusplus.com' }],
    tags: [
      {
        name: 'Web Account',
        description: 'Website account and Run review operations'
      }
    ],
    paths: {
      '/api/register/start': jsonOperation(
        'post',
        OkResponse,
        'Start account registration',
        WebApiRequestBodies.registerStart
      ),
      '/api/register/confirm': jsonOperation(
        'post',
        SignedInResponse,
        'Confirm account registration',
        WebApiRequestBodies.registerConfirm
      ),
      '/api/login': jsonOperation(
        'post',
        SignedInResponse,
        'Sign in',
        WebApiRequestBodies.login
      ),
      '/api/password/reset/start': jsonOperation(
        'post',
        OkResponse,
        'Start password reset',
        WebApiRequestBodies.resetStart
      ),
      '/api/password/reset/confirm': jsonOperation(
        'post',
        SignedInResponse,
        'Confirm password reset',
        WebApiRequestBodies.resetConfirm
      ),
      '/api/logout': jsonOperation(
        'post',
        OkResponse,
        'Sign out',
        WebApiRequestBodies.logout,
        undefined,
        false
      ),
      '/api/me': jsonOperation(
        'get',
        WebMeResponseSchema,
        'Read the signed-in account'
      ),
      '/api/runs': jsonOperation(
        'get',
        RunsResponse,
        'List the signed-in account Runs'
      ),
      '/api/runs/{runId}': jsonOperation(
        'get',
        RunResponse,
        'Read one Run',
        undefined,
        z.object({ runId: z.string() })
      ),
      '/api/runs/{runId}/payload': {
        get: {
          tags: ['Web Account'],
          summary: 'Read one Run payload',
          requestParams: { path: z.object({ runId: z.string() }) },
          responses: {
            '200': {
              description: 'The Run payload bytes',
              content: {
                [RUN_CONTENT_TYPE]: {
                  schema: z.string().meta({ format: 'binary' })
                }
              }
            },
            ...errors
          }
        }
      },
      '/api/runs/{runId}/review': jsonOperation(
        'get',
        runReviewResponse,
        'Read one Run review',
        undefined,
        z.object({ runId: z.string() })
      ),
      '/api/runs/{runId}/review/share': jsonOperation(
        'post',
        ReviewShareResponse,
        'Create a public review share',
        undefined,
        z.object({ runId: z.string() })
      ),
      '/api/reviews/shared/{shareId}': {
        get: {
          tags: ['Web Account'],
          summary: 'Read a public review share',
          requestParams: { path: z.object({ shareId: z.string() }) },
          responses: {
            '200': response(
              SharedReviewResponseSchema,
              'Read a public review share'
            ),
            ...errors,
            '429': response(
              ApiErrorResponse,
              'rate_limited: 60 requests per minute per client. Retry-After: 60 seconds.'
            )
          }
        }
      },
      '/api/reviews/achievements': jsonOperation(
        'get',
        ReviewAchievementsResponse,
        'Read review achievements'
      ),
      '/api/bind-code': jsonOperation(
        'post',
        BindCodeResponse,
        'Create a game account bind code',
        WebApiRequestBodies.bindCode,
        undefined,
        false
      ),
      '/api/unlink': jsonOperation(
        'post',
        OkResponse,
        'Unlink the game account',
        WebApiRequestBodies.unlink,
        undefined,
        false
      ),
      '/api/account/delete': jsonOperation(
        'post',
        OkResponse,
        'Delete the account',
        WebApiRequestBodies.accountDelete
      )
    }
  });
}

export { badgeId, titleId };
