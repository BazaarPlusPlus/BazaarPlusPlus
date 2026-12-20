import { describe, expect, test } from 'vitest';

import contract from '../../contracts/web-api.openapi.json';
import {
  buildWebApiOpenApiDocument,
  ReviewAchievementsResponse,
  WebApiRequestBodies
} from '../../src/http/web-schemas';

describe('the website account OpenAPI document', () => {
  test('matches the emitted contract', () => {
    expect(contract).toEqual(buildWebApiOpenApiDocument());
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
});
