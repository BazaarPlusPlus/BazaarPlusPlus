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
  const decoder = new TextDecoder('utf-8', { ignoreBOM: true });
  let text = '';
  let length = 0;
  try {
    for (;;) {
      const { done, value } = await reader.read();
      if (done) return text + decoder.decode();
      if (length + value.byteLength > limit) {
        await reader.cancel().catch(() => undefined);
        return null;
      }
      text += decoder.decode(value, { stream: true });
      length += value.byteLength;
    }
  } finally {
    reader.releaseLock();
  }
}
