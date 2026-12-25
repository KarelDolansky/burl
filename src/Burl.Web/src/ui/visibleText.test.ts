import { describe, expect, it } from 'vitest';
import { visibleText } from './visibleText';

describe('visibleText', () => {
  it('writes out characters that hide or reorder others', () => {
    expect(visibleText('evil\u202egnp.exe')).toBe('evil[U+202E]gnp.exe');
    expect(visibleText('ma\u200bin')).toBe('ma[U+200B]in');
    expect(visibleText('new\nline\t.txt')).toBe('new[U+000A]line[U+0009].txt');
    expect(visibleText('\u2066a\u2069\u00ad\ufeff')).toBe('[U+2066]a[U+2069][U+00AD][U+FEFF]');
  });

  it('leaves readable names alone', () => {
    for (const name of [
      'src/příliš žluťoučký.txt',
      'עברית/קובץ 1.txt',
      '👩\u200d💻.md',
      '🏴\u{e0067}\u{e0062}\u{e0073}\u{e0063}\u{e0074}\u{e007f}.md',
      'می\u200cخواهم',
      'a b',
    ]) {
      expect(visibleText(name)).toBe(name);
    }
  });
});
