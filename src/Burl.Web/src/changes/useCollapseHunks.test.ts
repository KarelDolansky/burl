import { cleanup, renderHook } from '@testing-library/react';
import { afterEach, describe, expect, it } from 'vitest';
import type { Hunk } from '../api/repositories';
import { useCollapseHunks } from './useCollapseHunks';

function hunkAt(line: number): Hunk[] {
  return [{ oldStart: line, oldCount: 1, newStart: line, newCount: 1 }];
}

interface Props {
  disk: Hunk[];
  edit: { hunks: Hunk[] | null } | null;
  layout: string;
}

function render(initialProps: Props) {
  return renderHook(({ disk, edit, layout }: Props) => useCollapseHunks(disk, edit, layout), {
    initialProps,
  });
}

describe('useCollapseHunks', () => {
  afterEach(() => {
    cleanup();
  });

  it('keeps the hunks of the disk while the user types', () => {
    const disk = hunkAt(1);
    const view = render({ disk, edit: null, layout: '3' });
    expect(view.result.current).toBe(disk);

    view.rerender({ disk, edit: { hunks: null }, layout: '3' });
    view.rerender({ disk, edit: { hunks: hunkAt(2) }, layout: '3' });
    expect(view.result.current).toBe(disk);
  });

  it('takes the hunks of the edit once when the old side or the layout changes under it', () => {
    const disk = hunkAt(1);
    const view = render({ disk, edit: null, layout: '3' });

    const newDisk = hunkAt(5);
    view.rerender({ disk: newDisk, edit: { hunks: null }, layout: '3' });
    expect(view.result.current).toBeNull();
    const edited = hunkAt(6);
    view.rerender({ disk: newDisk, edit: { hunks: edited }, layout: '3' });
    view.rerender({ disk: newDisk, edit: { hunks: hunkAt(7) }, layout: '3' });
    expect(view.result.current).toBe(edited);

    const again = hunkAt(8);
    view.rerender({ disk: newDisk, edit: { hunks: again }, layout: '5' });
    expect(view.result.current).toBe(again);
  });

  it('starts from the hunks of an edit that was there before, and follows the disk without one', () => {
    const disk = hunkAt(1);
    const edited = hunkAt(2);
    const view = render({ disk, edit: { hunks: edited }, layout: '3' });
    expect(view.result.current).toBe(edited);

    view.rerender({ disk, edit: null, layout: '3' });
    expect(view.result.current).toBe(disk);
  });
});
