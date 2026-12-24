import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it } from 'vitest';
import { RefLabelRow } from './RefLabelChip';
import type { RefLabel } from './refLabels';

const tags = (count: number): RefLabel[] =>
  Array.from({ length: count }, (_, index) => ({
    key: `refs/tags/v${String(index + 1)}`,
    text: `v${String(index + 1)}`,
    kind: 'tag',
    current: false,
  }));

describe('RefLabelRow', () => {
  afterEach(cleanup);

  it('shows all labels when there are few', () => {
    render(<RefLabelRow labels={tags(5)} />);

    expect(screen.getAllByTitle(/^v\d$/).map((label) => label.textContent)).toEqual([
      'v1',
      'v2',
      'v3',
      'v4',
      'v5',
    ]);
  });

  it('counts the ones that would take the place of the subject and names them in the tooltip', () => {
    render(<RefLabelRow labels={tags(7)} />);

    expect(screen.getAllByTitle(/^v\d$/)).toHaveLength(4);
    expect(screen.getByText('+3').title).toBe('v5\nv6\nv7');
  });
});
