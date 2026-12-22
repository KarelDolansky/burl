import { describe, expect, it } from 'vitest';
import { commitUrl, fileUrl, issueUrl, messageParts } from './links';

const repository = {
  remote: 'origin',
  owner: 'example-org',
  name: 'app',
  url: 'https://github.com/example-org/app',
};

describe('links', () => {
  it('points to commits, files with lines and issues', () => {
    expect(commitUrl(repository, 'c4653c6')).toBe('https://github.com/example-org/app/commit/c4653c6');
    expect(fileUrl(repository, 'c4653c6', 'src/a b#1.txt', 12)).toBe(
      'https://github.com/example-org/app/blob/c4653c6/src/a%20b%231.txt#L12',
    );
    expect(fileUrl(repository, 'c4653c6', 'README.md')).toBe(
      'https://github.com/example-org/app/blob/c4653c6/README.md',
    );
    expect(issueUrl(repository, 42)).toBe('https://github.com/example-org/app/issues/42');
  });
});

describe('messageParts', () => {
  it('finds issue references and keeps the text around them', () => {
    expect(messageParts('fix: crash on start (#42), see GH-7')).toEqual([
      { kind: 'text', start: 0, text: 'fix: crash on start (' },
      { kind: 'issue', start: 21, text: '#42', issue: 42 },
      { kind: 'text', start: 24, text: '), see ' },
      { kind: 'issue', start: 31, text: 'GH-7', issue: 7 },
    ]);
  });

  it('leaves URLs, entities, other repositories and colours as text', () => {
    for (const text of [
      'https://example.test/page#12',
      'a &#38; b',
      'other-org/app#3',
      'colour #123abc',
      'issue ##5',
      'zero #0',
    ]) {
      expect(messageParts(text)).toEqual([{ kind: 'text', start: 0, text }]);
    }
  });
});
