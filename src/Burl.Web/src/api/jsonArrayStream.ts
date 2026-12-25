import { JsonArrayReader } from './jsonArrayReader';

/**
 * The elements of a JSON array response in batches, as they arrive. Ending the loop early closes the response, so the
 * host stops the command that writes it.
 */
export async function* readJsonArray<T>(body: ReadableStream<Uint8Array> | null): AsyncGenerator<T[]> {
  if (body === null) {
    throw new Error('The response has no body.');
  }
  const reader = new JsonArrayReader();
  const decoder = new TextDecoder();
  const stream = body.getReader();
  try {
    for (;;) {
      const { done, value } = await stream.read();
      if (done) {
        break;
      }
      const elements = reader.push(decoder.decode(value, { stream: true })) as T[];
      if (elements.length > 0) {
        yield elements;
      }
    }
    const rest = reader.push(decoder.decode()) as T[];
    reader.end();
    if (rest.length > 0) {
      yield rest;
    }
  } finally {
    await stream.cancel();
  }
}
