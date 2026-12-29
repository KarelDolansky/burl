import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { HeadChoices } from '../api/repair';
import { json, mockApi, problem, type Handler } from '../test/mockApi';
import { HeadRepairDialog } from './HeadRepairDialog';

const commit = 'a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1';

function show(choices: Partial<HeadChoices>, answer?: Handler) {
  const bodies: unknown[] = [];
  mockApi({
    'POST /api/repos/repair-head': async (request, url) => {
      bodies.push(await request.json());
      return answer?.(request, url) ?? json({ id: 'repair-1' });
    },
  });
  const onRepaired = vi.fn(() => Promise.resolve());
  const onClose = vi.fn();
  render(
    <QueryClientProvider client={new QueryClient()}>
      <HeadRepairDialog
        path="/work/app"
        choices={{ branch: null, commit: null, branches: [], isInTables: false, ...choices }}
        onRepaired={onRepaired}
        onClose={onClose}
      />
    </QueryClientProvider>,
  );
  return { bodies, onRepaired, onClose };
}

const repairButton = () => screen.getByRole<HTMLButtonElement>('button', { name: 'Repair' });

describe('HeadRepairDialog', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('suggests no branch when nothing tells which one it was', async () => {
    const { bodies, onRepaired, onClose } = show({ branches: ['main', 'topic'] });

    expect(repairButton().disabled).toBe(true);
    fireEvent.change(screen.getByRole('combobox'), { target: { value: 'topic' } });
    fireEvent.click(repairButton());

    await vi.waitFor(() => {
      expect(onClose).toHaveBeenCalledOnce();
    });
    expect(bodies).toEqual([{ path: '/work/app', branch: 'topic', commit: null }]);
    expect(onRepaired).toHaveBeenCalledWith('repair-1', { branch: 'topic', commit: null });
  });

  it('suggests no branch that another working tree has checked out', () => {
    show({ branch: 'topic', branches: ['main'] });

    expect(screen.getByRole<HTMLSelectElement>('combobox').value).toBe('');
    expect(repairButton().disabled).toBe(true);
  });

  it('suggests the commit that was checked out without a branch', async () => {
    const { bodies } = show({ commit, branches: ['main'] });

    expect(screen.getByRole('option', { selected: true }).textContent).toContain('a1a1a1a, a commit without');
    fireEvent.click(repairButton());

    await vi.waitFor(() => {
      expect(bodies).toEqual([{ path: '/work/app', branch: null, commit }]);
    });
  });

  it('asks for a name before the first commit', async () => {
    const { bodies } = show({});

    expect(repairButton().disabled).toBe(true);
    fireEvent.change(screen.getByRole('textbox', { name: 'Name of the branch' }), {
      target: { value: ' main ' },
    });
    fireEvent.click(repairButton());

    await vi.waitFor(() => {
      expect(bodies).toEqual([{ path: '/work/app', branch: 'main', commit: null }]);
    });
  });

  it('has nothing to choose when git keeps the branch elsewhere', async () => {
    const { bodies } = show({ isInTables: true });

    expect(screen.queryByRole('combobox')).toBeNull();
    fireEvent.click(repairButton());

    await vi.waitFor(() => {
      expect(bodies).toEqual([{ path: '/work/app', branch: null, commit: null }]);
    });
  });

  it('stays open with the reason when HEAD was not written', async () => {
    const { onRepaired, onClose } = show({ branch: 'main', branches: ['main'] }, () =>
      problem(409, 'head-lock', 'Another program is changing HEAD.'),
    );

    fireEvent.click(repairButton());

    expect((await screen.findByRole('alert')).textContent).toContain('Another program is changing HEAD.');
    expect(onRepaired).not.toHaveBeenCalled();
    expect(onClose).not.toHaveBeenCalled();
  });

  it('writes HEAD only once when only what follows failed', async () => {
    const { bodies, onRepaired, onClose } = show({ branch: 'main', branches: ['main'] });
    onRepaired.mockRejectedValueOnce(new Error('The repository did not open.'));

    fireEvent.click(repairButton());
    fireEvent.click(await screen.findByRole('button', { name: 'Try again' }));

    await vi.waitFor(() => {
      expect(onClose).toHaveBeenCalledOnce();
    });
    expect(bodies).toHaveLength(1);
    expect(onRepaired).toHaveBeenCalledTimes(2);
  });
});
