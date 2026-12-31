import type { Env } from '../env';
import { apiError, HttpError } from '../errors';
import { contractVersion, integrityHeader, logError } from '../observability';
import { authenticateServiceToken, type ServiceScope } from './auth';
import {
  htmlResponse,
  jsonError,
  jsonResponse,
  noContentResponse
} from './json';
import type { RouteDocs } from './openapi';
import { ROUTES } from './routes';

export interface HandlerContext {
  readonly request: Request;
  readonly env: Env;
  readonly requestId: string;
}

export type HandlerResult =
  | { readonly status: number; readonly body: unknown }
  | { readonly status: number; readonly html: string }
  | { readonly status: 204 };

export type RouteHandler = (context: HandlerContext) => Promise<HandlerResult>;

export interface RouteDefinition {
  readonly path: string;
  readonly method: 'GET' | 'POST' | 'DELETE';
  readonly auth?: ServiceScope;
  readonly handler: RouteHandler;
  readonly docs: RouteDocs;
}

interface IndexedPath {
  readonly methods: string[];
  readonly byMethod: Map<string, RouteDefinition>;
}

function indexRoutes(
  routes: readonly RouteDefinition[]
): Map<string, IndexedPath> {
  const paths = new Map<string, IndexedPath>();
  for (const route of routes) {
    let indexed = paths.get(route.path);
    if (indexed === undefined) {
      indexed = { methods: [], byMethod: new Map() };
      paths.set(route.path, indexed);
    }
    indexed.methods.push(route.method);
    indexed.byMethod.set(route.method, route);
  }
  return paths;
}

function errorResponse(
  error: HttpError,
  requestId: string,
  headers?: HeadersInit
): Response {
  return jsonError(
    {
      code: error.code,
      message: error.message,
      retryable: error.retryable,
      details: error.details
    },
    error.status,
    requestId,
    headers
  );
}

function authDenial(
  outcome: ReturnType<typeof authenticateServiceToken>
): HttpError {
  if (outcome === 'insufficient_scope') {
    return apiError(
      'insufficient_scope',
      'The service token does not grant access to this route'
    );
  }
  if (outcome === 'invalid_configuration') {
    return apiError('internal_error', 'Service token configuration is invalid');
  }
  return apiError('unauthorized', 'A valid service token is required');
}

const paths = indexRoutes(ROUTES);

export async function fetch(request: Request, env: Env): Promise<Response> {
  const requestId = request.headers.get('CF-Ray') ?? crypto.randomUUID();
  const path = new URL(request.url).pathname;
  const indexed = paths.get(path);
  if (
    indexed === undefined ||
    (env.PUBLIC_DOCS_ENABLED !== 'true' &&
      (path === '/openapi.json' || path === '/docs'))
  ) {
    return errorResponse(apiError('not_found', 'Route not found'), requestId);
  }
  const route = indexed.byMethod.get(request.method);
  if (route === undefined) {
    return errorResponse(
      apiError('method_not_allowed', 'Method not allowed'),
      requestId,
      {
        Allow: indexed.methods.join(', ')
      }
    );
  }

  if (route.auth !== undefined) {
    const outcome = authenticateServiceToken(request, env, route.auth);
    if (outcome !== 'authorized') {
      const denial = authDenial(outcome);
      const telemetry =
        outcome === 'invalid_configuration'
          ? { status: 500, code: 'invalid_configuration' }
          : { status: denial.status, code: denial.code };
      logError('worker.http_error', {
        request_id: requestId,
        route: path,
        ...telemetry,
        ...(outcome === 'invalid_configuration'
          ? {}
          : { reason: 'auth_denied' })
      });
      return errorResponse(denial, requestId);
    }
  }

  try {
    const result = await route.handler({ request, env, requestId });
    if ('html' in result) {
      return htmlResponse(result.html, { status: result.status, requestId });
    }
    if (!('body' in result)) {
      return noContentResponse({ requestId });
    }
    return jsonResponse(result.body, {
      status: result.status,
      requestId
    });
  } catch (error) {
    if (error instanceof HttpError) {
      if (error.status >= 400) {
        const rawReason = error.details?.reason;
        const reason =
          error.code === 'invalid_bundle' &&
          typeof rawReason === 'string' &&
          /^[a-z][a-z0-9_]{0,63}$/.test(rawReason)
            ? rawReason
            : undefined;
        logError('worker.http_error', {
          request_id: requestId,
          route: path,
          status: error.status,
          code: error.code,
          integrity_header:
            path === '/bundles' ? integrityHeader(request) : undefined,
          ...(reason === undefined ? {} : { reason }),
          ...(path === '/bundles' && request.headers.has('X-BPP-Mod-Version')
            ? {
                bundler_version: contractVersion(
                  request.headers.get('X-BPP-Mod-Version')
                )
              }
            : {})
        });
      }
      return errorResponse(error, requestId, error.headers);
    }
    logError('worker.internal_error', {
      request_id: requestId,
      route: path,
      error_name: error instanceof Error ? error.name : 'unknown',
      reason: 'unclassified_exception'
    });
    return errorResponse(
      apiError('internal_error', 'An internal error occurred'),
      requestId
    );
  }
}
