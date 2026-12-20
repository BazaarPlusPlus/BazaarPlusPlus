import { describe, expect, test } from 'vitest';

import contract from '../../contracts/web-api.openapi.json';
import { buildWebApiOpenApiDocument } from '../../src/http/web-schemas';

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
});
