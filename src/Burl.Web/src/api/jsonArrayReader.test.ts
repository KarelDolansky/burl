import { describe, expect, it } from 'vitest';
import { JsonArrayReader } from './jsonArrayReader';

const sample = [
  { id: 'a', nested: { text: 'braces } ] and "quotes" \\ inside', list: [1, 2] }, value: null },
  { id: 'b', nested: null, value: 'ž' },
  42,
  'plain, string',
  [3, { deep: true }],
];

function readInPieces(text: string, size: number): unknown[] {
  const reader = new JsonArrayReader();
  const elements: unknown[] = [];
  for (let index = 0; index < text.length; index += size) {
    elements.push(...reader.push(text.slice(index, index + size)));
  }
  reader.end();
  return elements;
}

describe('JsonArrayReader', () => {
  it('returns every element of an array however the text is split', () => {
    const text = JSON.stringify(sample, null, 1);
    for (const size of [1, 2, 3, 7, 16, text.length]) {
      expect(readInPieces(text, size)).toEqual(sample);
    }
  });

  it('returns an object as soon as it closes', () => {
    const reader = new JsonArrayReader();

    expect(reader.push('[{"a":1}')).toEqual([{ a: 1 }]);
    expect(reader.push(',{"b":')).toEqual([]);
    expect(reader.push('2}]')).toEqual([{ b: 2 }]);
    reader.end();
  });

  it('reads an empty array', () => {
    const reader = new JsonArrayReader();

    expect(reader.push(' [ ] ')).toEqual([]);
    reader.end();
  });

  it('refuses an array that ends early or is not an array', () => {
    const early = new JsonArrayReader();
    early.push('[{"a":1},');
    expect(() => {
      early.end();
    }).toThrow(SyntaxError);
    expect(() => new JsonArrayReader().push('{"a":1}')).toThrow('Expected one JSON array');
    expect(() => new JsonArrayReader().push('[1] [2]')).toThrow('Expected one JSON array');
  });
});
