import { env } from 'cloudflare:test';
import { describe, expect, test } from 'vitest';
import type { z } from 'zod';

import ghostSummary from '../../contracts/v6/ghost-summary.response.json';
import { ROUTES } from '../../src/http/routes';
import worker from '../../src/index';
import bazaarDbPage from '../goldens/bazaardb-page.json';
import collectionPage from '../goldens/collection-page.json';
import ingestDuplicate from '../goldens/ingest-screenshot-duplicate.json';
import ingestStored from '../goldens/ingest-stored.json';

const ORIGIN = 'https://mod-api-v6.bazaarplusplus.com';

interface OpenApiDocument {
  openapi: string;
  paths: Record<string, Record<string, { responses: Record<string, unknown> }>>;
}

async function fetchDocument(): Promise<OpenApiDocument> {
  const response = await worker.fetch(
    new Request(`${ORIGIN}/openapi.json`),
    env
  );
  expect(response.status).toBe(200);
  expect(response.headers.get('content-type')).toBe(
    'application/json; charset=utf-8'
  );
  return response.json();
}

function documentedSchema(
  path: string,
  method: string,
  status: number
): z.ZodType {
  const route = ROUTES.find(
    (candidate) => candidate.path === path && candidate.method === method
  );
  const responses = route?.docs.responses as
    | Record<
        string,
        { content?: { 'application/json'?: { schema?: z.ZodType } } }
      >
    | undefined;
  const schema =
    responses?.[String(status)]?.content?.['application/json']?.schema;
  if (schema === undefined) {
    throw new Error(`${method} ${path} documents no JSON ${status} response`);
  }
  return schema;
}

describe.each(['/docs', '/openapi.json'])(
  'public documentation at %s',
  (path) => {
    test.each([undefined, 'false'])(
      'hides all methods when PUBLIC_DOCS_ENABLED is %s',
      async (flag) => {
        const bindings = { ...env, PUBLIC_DOCS_ENABLED: flag };
        for (const method of ['GET', 'POST']) {
          const response = await worker.fetch(
            new Request(ORIGIN + path, { method }),
            bindings
          );
          expect(response.status).toBe(404);
          expect(response.headers.has('Allow')).toBe(false);
          expect(await response.json()).toMatchObject({
            error: { code: 'not_found', message: 'Route not found' }
          });
        }
      }
    );

    test('serves GET when explicitly enabled', async () => {
      const response = await worker.fetch(new Request(ORIGIN + path), {
        ...env,
        PUBLIC_DOCS_ENABLED: 'true'
      });
      expect(response.status).toBe(200);
    });
  }
);

describe('the OpenAPI document', () => {
  test('matches its golden', async () => {
    const document = await fetchDocument();
    await expect(`${JSON.stringify(document, null, 2)}\n`).toMatchFileSnapshot(
      '../goldens/openapi.json'
    );
  });

  test('lists exactly the route table', async () => {
    const document = await fetchDocument();
    expect(document.openapi).toBe('3.1.0');
    const documented = Object.entries(document.paths).flatMap(([path, item]) =>
      Object.keys(item).map((method) => `${method.toUpperCase()} ${path}`)
    );
    expect(documented.sort()).toEqual(
      ROUTES.map((r) => `${r.method} ${r.path}`).sort()
    );
  });

  test('marks Authorization as required on inbox and resolve while keeping legacy discovery optional', async () => {
    const document = (await fetchDocument()) as unknown as {
      paths: Record<
        string,
        Record<
          string,
          {
            parameters?: Array<{
              name: string;
              in: string;
              required?: boolean;
            }>;
          }
        >
      >;
    };
    const authParam = (path: string, method: string) =>
      document.paths[path]?.[method]?.parameters?.find(
        (param) => param.in === 'header' && param.name === 'Authorization'
      );
    expect(authParam('/ghost-battles/inbox', 'get')?.required).toBe(true);
    expect(authParam('/ghost-battles/inbox/poll', 'get')?.required).toBe(true);
    expect(authParam('/ghost-battles/resolve', 'post')?.required).toBe(true);
    expect(authParam('/ghost-battles', 'get')?.required).not.toBe(true);
  });
});

test.each([
  ['/bundles', 'GET', collectionPage],
  ['/bazaardb/bundles', 'GET', bazaarDbPage],
  ['/bundles', 'POST', ingestStored],
  ['/bundles', 'POST', ingestDuplicate],
  ['/ghost-battles', 'GET', { status: 200, body: ghostSummary }]
])('%s %s responses match the documented schema', (path, method, golden) => {
  const result = documentedSchema(path, method, golden.status).safeParse(
    golden.body
  );
  expect(result.error?.issues).toBeUndefined();
});

test('GET /health matches the documented schema', async () => {
  const response = await worker.fetch(
    new Request(`${ORIGIN}/health`),
    {} as Cloudflare.Env
  );
  const result = documentedSchema('/health', 'GET', 200).safeParse(
    await response.json()
  );
  expect(result.error?.issues).toBeUndefined();
});

test('GET /docs serves the Scalar reference for the document', async () => {
  const response = await worker.fetch(new Request(`${ORIGIN}/docs`), {
    PUBLIC_DOCS_ENABLED: 'true'
  } as Cloudflare.Env);
  expect(response.status).toBe(200);
  expect(response.headers.get('content-type')).toBe('text/html; charset=utf-8');
  expect(response.headers.get('x-request-id')).toBeTruthy();
  const html = await response.text();
  expect(html).toMatch(
    /cdn\.jsdelivr\.net\/npm\/@scalar\/api-reference@\d+\.\d+\.\d+"/
  );
  expect(html).toContain('url: "/openapi.json"');
});
