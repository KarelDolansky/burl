import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it } from 'vitest';
import { ChangeNote } from './ChangeNote';

describe('ChangeNote', () => {
  afterEach(cleanup);

  it('shows nothing when only lines changed', () => {
    const { container } = render(<ChangeNote mode={null} lineEndings={null} />);
    expect(container.childElementCount).toBe(0);
  });

  it.each([
    ['100644', '100755', 'now executable'],
    ['100755', '100644', 'no longer executable'],
    ['100755', '120000', 'file → symbolic link'],
    ['120000', '100644', 'symbolic link → file'],
    ['160000', '100644', 'submodule → file'],
  ])('names the change of the mode %s to %s', (old, current, text) => {
    render(<ChangeNote mode={{ old, new: current }} lineEndings={null} />);
    expect(screen.getByText(text).title).toBe(`File mode changed: ${old} → ${current}`);
  });

  it('says when nothing but the line endings changed', () => {
    render(<ChangeNote mode={null} lineEndings={{ old: 'Lf', new: 'CrLf', only: true }} />);
    expect(screen.getByText('only line endings: LF → CRLF')).toBeDefined();
  });

  it('names the line endings of changed lines', () => {
    render(<ChangeNote mode={null} lineEndings={{ old: 'Mixed', new: 'Lf', only: false }} />);
    expect(screen.getByText('mixed → LF').title).toBe('Line endings of changed lines: mixed → LF');
  });
});
