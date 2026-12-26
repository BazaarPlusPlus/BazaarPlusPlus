import { describe, expect, test } from 'vitest';

import contract from '../../contracts/web-api.openapi.json';
import {
  buildWebApiOpenApiDocument,
  ReviewAchievementsResponse,
  SharedReviewResponseSchema,
  WebApiRequestBodies
} from '../../src/http/web-schemas';

describe('the website account OpenAPI document', () => {
  test('matches the emitted contract', () => {
    expect(contract).toEqual(buildWebApiOpenApiDocument());
  });

  test('requires a nullable season peak on account records', () => {
    const record = contract.components.schemas.AccountRecord;
    expect(record.required).toContain('final_player_peak_rating');
    expect(record.properties.final_player_peak_rating).toEqual(
      record.properties.final_player_rating
    );
  });

  test('contains every WebApi route', () => {
    const document = buildWebApiOpenApiDocument();
    expect(Object.keys(document.paths ?? {}).sort()).toEqual(
      [
        '/api/account/delete',
        '/api/bind-code',
        '/api/login',
        '/api/logout',
        '/api/me',
        '/api/password/reset/confirm',
        '/api/password/reset/start',
        '/api/register/confirm',
        '/api/register/start',
        '/api/reviews/achievements',
        '/api/reviews/shared/{shareId}',
        '/api/runs',
        '/api/runs/{runId}',
        '/api/runs/{runId}/payload',
        '/api/runs/{runId}/review',
        '/api/runs/{runId}/review/share',
        '/api/unlink'
      ].sort()
    );
  });

  test('describes sparse achievements and Turnstile-protected requests', () => {
    expect(
      ReviewAchievementsResponse.safeParse({
        totalReviewed: 0,
        titles: {},
        badges: {}
      }).success
    ).toBe(true);
    expect(
      WebApiRequestBodies.registerStart.safeParse({
        email: 'player@example.com',
        turnstile_token: ['turnstile', 'test', 'token'].join('-')
      }).success
    ).toBe(true);
    expect(
      WebApiRequestBodies.login.safeParse({
        email: 'player@example.com',
        password: 'password',
        turnstile_token: ['turnstile', 'test', 'token'].join('-')
      }).success
    ).toBe(true);
    expect(
      WebApiRequestBodies.registerStart.safeParse({
        email: 'player@example.com'
      }).success
    ).toBe(false);
  });

  test('marks optional guard bodies as optional and reviews as typed responses', () => {
    const document = buildWebApiOpenApiDocument();
    const paths = document.paths as Record<string, any>;
    expect(paths['/api/logout'].post.requestBody.required).toBe(false);
    expect(paths['/api/bind-code'].post.requestBody.required).toBe(false);
    expect(paths['/api/unlink'].post.requestBody.required).toBe(false);
    expect(
      paths['/api/runs/{runId}/review'].get.responses['200'].content[
        'application/json'
      ].schema.$ref
    ).toBe('#/components/schemas/RunReviewResponse');
    expect(
      paths['/api/reviews/shared/{shareId}'].get.responses['200'].content[
        'application/json'
      ].schema.$ref
    ).toBe('#/components/schemas/SharedReviewResponse');
  });

  test('documents shared review throttling', () => {
    const shared = contract.paths['/api/reviews/shared/{shareId}'].get;
    expect(shared.responses['429'].description).toContain('rate_limited');
  });

  test('validates the complete shared review wire payload', () => {
    expect(
      SharedReviewResponseSchema.safeParse({
        v: 1,
        rev: 'review-v1',
        s: null,
        title: null,
        badges: [],
        n: 0,
        t1: 0,
        t2: 0,
        hl: [],
        c: [],
        shareId: 'abc1234567',
        hero: null,
        wins: 10,
        losses: 2,
        prestige: 20,
        days: 8,
        storedAtMs: 1,
        expiresAtMs: 2
      }).success
    ).toBe(true);
  });
});
