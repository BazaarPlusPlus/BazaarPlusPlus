export function jsonResponse(
  body: unknown,
  init: ResponseInit & { requestId: string }
): Response {
  const headers = new Headers(init.headers);
  headers.set('Content-Type', 'application/json; charset=utf-8');
  headers.set('Cache-Control', 'no-store');
  headers.set('X-Request-Id', init.requestId);

  return new Response(JSON.stringify(body), {
    ...init,
    headers
  });
}

export function htmlResponse(
  html: string,
  init: ResponseInit & { requestId: string }
): Response {
  const headers = new Headers(init.headers);
  headers.set('Content-Type', 'text/html; charset=utf-8');
  headers.set('Cache-Control', 'no-store');
  headers.set('X-Request-Id', init.requestId);

  return new Response(html, {
    ...init,
    headers
  });
}

export function noContentResponse(init: {
  requestId: string;
  headers?: HeadersInit;
}): Response {
  const headers = new Headers(init.headers);
  headers.set('Cache-Control', 'no-store');
  headers.set('X-Request-Id', init.requestId);

  return new Response(null, {
    status: 204,
    headers
  });
}

export function jsonError(
  error: {
    code: string;
    message: string;
    retryable: boolean;
    details?: Record<string, unknown>;
  },
  status: number,
  requestId: string,
  headers?: HeadersInit
): Response {
  return jsonResponse(
    {
      error: {
        ...error,
        request_id: requestId
      }
    },
    {
      status,
      requestId,
      headers
    }
  );
}
