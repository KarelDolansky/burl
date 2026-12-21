import { describe, expect, it } from 'vitest';
import type { GitRef } from '../api/history';
import { refLabelsByCommit } from './refLabels';
import { testTip } from '../test/refs';

const a = 'a'.repeat(40);
const b = 'b'.repeat(40);

function ref(kind: GitRef['kind'], name: string, commit: string, isHead = false): GitRef {
  const prefix = kind === 'Branch' ? 'refs/heads/' : kind === 'RemoteBranch' ? 'refs/remotes/' : 'refs/tags/';
  return { kind, name, fullName: prefix + name, commit, isHead, tip: testTip };
}

describe('refLabelsByCommit', () => {
  it('puts the checked-out branch first, then branches, remote branches and tags by name', () => {
    const labels = refLabelsByCommit(
      [
        ref('Tag', 'v1.0', a),
        ref('RemoteBranch', 'origin/main', a),
        ref('Branch', 'zeta', a),
        ref('Branch', 'main', a, true),
        ref('Branch', 'alpha', a),
        ref('Branch', 'topic', b),
      ],
      null,
    );

    expect(labels.get(a)?.map((label) => label.text)).toEqual([
      'main',
      'alpha',
      'zeta',
      'origin/main',
      'v1.0',
    ]);
    expect(labels.get(a)?.[0]).toMatchObject({ kind: 'branch', current: true });
    expect(labels.get(b)?.map((label) => label.text)).toEqual(['topic']);
  });

  it('labels a detached HEAD', () => {
    const labels = refLabelsByCommit([ref('Branch', 'main', a)], b);

    expect(labels.get(b)).toEqual([{ key: 'HEAD', text: 'HEAD', kind: 'head', current: true }]);
  });
});
