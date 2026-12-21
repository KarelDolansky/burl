import { describe, expect, it } from 'vitest';
import type { CommitSummary, GitRef } from '../api/history';
import { pickerSections } from './revisionOptions';
import { testTip } from '../test/refs';

const main = 'a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1';
const topic = 'b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2';

function tag(name: string): GitRef {
  return { kind: 'Tag', name, fullName: `refs/tags/${name}`, commit: main, isHead: false, tip: testTip };
}

const refs: GitRef[] = [
  { kind: 'Branch', name: 'main', fullName: 'refs/heads/main', commit: main, isHead: true, tip: testTip },
  {
    kind: 'Branch',
    name: 'feature/login',
    fullName: 'refs/heads/feature/login',
    commit: topic,
    isHead: false,
    tip: testTip,
  },
  {
    kind: 'RemoteBranch',
    name: 'origin/main',
    fullName: 'refs/remotes/origin/main',
    commit: main,
    isHead: false,
    tip: testTip,
  },
  tag('v1.0'),
];

const commits: CommitSummary[] = [
  {
    id: topic,
    parents: [main],
    authorName: 'Alice Example',
    authorEmail: 'alice@example.com',
    authorDate: '2024-01-15T09:01:00Z',
    subject: 'Validate the login form',
  },
];

const titles = (filter: string) =>
  pickerSections(refs, commits, filter, 'Recent commits of this file').map((section) => section.title);

describe('pickerSections', () => {
  it('groups refs by kind and lists the commits', () => {
    expect(
      pickerSections(refs, commits, '', 'Recent commits of this file').map((section) => [
        section.title,
        section.options.length,
      ]),
    ).toEqual([
      ['Branches', 2],
      ['Remote branches', 1],
      ['Tags', 1],
      ['Recent commits of this file', 1],
    ]);
  });

  it('filters by name, subject, author and commit id, and offers the text as a revision', () => {
    expect(titles('LOGIN')).toEqual(['Branches', 'Recent commits of this file', 'Revision']);
    expect(titles('b2b2')).toEqual(['Recent commits of this file', 'Revision']);
    expect(titles('alice')).toEqual(['Recent commits of this file', 'Revision']);
    expect(pickerSections(refs, commits, ' HEAD~3 ', 'Recent commits of this file').at(-1)?.options).toEqual([
      { kind: 'expression', expression: 'HEAD~3' },
    ]);
  });

  it('does not offer a revision that is exactly a ref name', () => {
    expect(titles('v1.0')).toEqual(['Tags']);
  });

  it('limits long sections and counts what is left out', () => {
    const many = Array.from({ length: 130 }, (_, index) => tag(`v${String(index)}`));

    const tags = pickerSections(many, [], '', 'Recent commits of this file').find(
      (section) => section.title === 'Tags',
    );

    expect(tags?.options).toHaveLength(100);
    expect(tags?.hidden).toBe(30);
  });
});
