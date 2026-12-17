import { api } from './client';
import { unwrap } from './problem';
import type { components } from './schema';

export type EncodingChoice = components['schemas']['EncodingChoice'];
export type EncodingSource = NonNullable<components['schemas']['EncodingSource']>;

export async function fetchEncodings(): Promise<EncodingChoice[]> {
  return unwrap('GET /api/encodings', await api.GET('/api/encodings'));
}
