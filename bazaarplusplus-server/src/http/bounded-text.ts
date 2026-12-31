// A null result means the byte limit was exceeded.
export async function readBoundedText(
  message: Request | Response,
  limit: number
): Promise<string | null> {
  const body = message.body;
  if (Number(message.headers.get('Content-Length')) > limit) {
    await body?.cancel().catch(() => undefined);
    return null;
  }
  if (!body) return '';
  const reader = body.getReader();
  const bytes = new Uint8Array(limit);
  let length = 0;
  try {
    for (;;) {
      const { done, value } = await reader.read();
      if (done) return new TextDecoder().decode(bytes.subarray(0, length));
      if (length + value.byteLength > limit) {
        await reader.cancel().catch(() => undefined);
        return null;
      }
      bytes.set(value, length);
      length += value.byteLength;
    }
  } finally {
    reader.releaseLock();
  }
}
