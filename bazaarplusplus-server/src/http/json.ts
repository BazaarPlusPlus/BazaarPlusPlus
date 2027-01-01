import { apiError, HttpError } from '../errors';

export async function readBoundedText(
  request: Request,
  maxBytes: number
): Promise<string> {
  const reader = request.body?.getReader();
  const tooLarge = () =>
    apiError('invalid_body', `Request body exceeds ${maxBytes} bytes`);
  try {
    if (Number(request.headers.get('Content-Length')) > maxBytes) {
      await reader?.cancel();
      throw tooLarge();
    }
    if (!reader) return '';
    const decoder = new TextDecoder('utf-8', { ignoreBOM: true });
    let bytes = 0;
    let text = '';
    while (true) {
      // oxlint-disable-next-line no-await-in-loop -- read chunks in order.
      const { done, value } = await reader.read();
      if (done) return text + decoder.decode();
      bytes += value.byteLength;
      if (bytes > maxBytes) {
        await reader.cancel();
        throw tooLarge();
      }
      text += decoder.decode(value, { stream: true });
    }
  } catch (error) {
    if (error instanceof HttpError) throw error;
    throw apiError('invalid_body', 'Failed to read request body');
  } finally {
    reader?.releaseLock();
  }
}

function responseHeaders(init: {
  requestId: string;
  headers?: HeadersInit;
}): Headers {
  const headers = new Headers(init.headers);
  headers.set('Cache-Control', 'no-store');
  headers.set('X-Request-Id', init.requestId);
  if (!headers.has('X-Content-Type-Options')) {
    headers.set('X-Content-Type-Options', 'nosniff');
  }
  if (!headers.has('Referrer-Policy')) {
    headers.set('Referrer-Policy', 'no-referrer');
  }
  return headers;
}

export function jsonResponse(
  body: unknown,
  init: ResponseInit & { requestId: string }
): Response {
  const headers = responseHeaders(init);
  headers.set('Content-Type', 'application/json; charset=utf-8');

  return new Response(JSON.stringify(body), {
    ...init,
    headers
  });
}

export function htmlResponse(
  html: string,
  init: ResponseInit & { requestId: string }
): Response {
  const headers = responseHeaders(init);
  headers.set('Content-Type', 'text/html; charset=utf-8');
  headers.set('X-Frame-Options', 'DENY');

  return new Response(html, {
    ...init,
    headers
  });
}

export function noContentResponse(init: {
  requestId: string;
  headers?: HeadersInit;
}): Response {
  const headers = responseHeaders(init);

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
