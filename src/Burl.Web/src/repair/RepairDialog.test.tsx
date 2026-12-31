import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { BrokenObject, HeadChoices, RepairPlan, RepairResult } from '../api/repair';
import { RepositoryStatesProvider } from '../app/RepositoryStatesProvider';
import { EditBuffersProvider } from '../edit/EditBuffersProvider';
import { json, mockApi, problem, type Handler } from '../test/mockApi';
import { RepairDialog } from './RepairDialog';
import { RepairNotice } from './RepairNotice';

const repoId = '00000000000000aa';
const repair = `/api/repos/${repoId}/repair`;

const commit: BrokenObject = {
  id: 'c1c1c1c1c1c1c1c1c1c1c1c1c1c1c1c1c1c1c1c1',
  kind: 'Commit',
  path: null,
  subject: 'Add a retry limit',
  isMissing: false,
  source: 'Reflog',
  borrowedFrom: null,
  isInDamagedPack: false,
};
const root: BrokenObject = {
  id: 'd2d2d2d2d2d2d2d2d2d2d2d2d2d2d2d2d2d2d2d2',
  kind: 'Directory',
  path: '',
  subject: null,
  isMissing: false,
  source: 'WorkingTree',
  borrowedFrom: null,
  isInDamagedPack: false,
};
const lostFile: BrokenObject = {
  id: 'f3f3f3f3f3f3f3f3f3f3f3f3f3f3f3f3f3f3f3f3',
  kind: 'File',
  path: 'src/app.ts',
  subject: null,
  isMissing: false,
  source: 'None',
  borrowedFrom: null,
  isInDamagedPack: false,
};
const whole: RepairPlan = { index: 'Whole', objects: [], skippedFiles: 0 };

function resultOf(change: Partial<RepairResult>): RepairResult {
  return {
    id: '20260102-100000-abcd',
    copiesDirectory: '/state/repairs/20260102-100000-abcd',
    keptUntil: '2026-02-01T10:00:00+00:00',
    isIndexRepaired: false,
    restored: [],
    lost: [],
    left: whole,
    problem: null,
    ...change,
  };
}

function show(handlers: Record<string, Handler>) {
  const calls = mockApi(handlers);
  const onClose = vi.fn();
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <RepositoryStatesProvider>
        <EditBuffersProvider>
          <RepairNotice repoId={repoId} />
          <RepairDialog repoId={repoId} onClose={onClose} />
        </EditBuffersProvider>
      </RepositoryStatesProvider>
    </QueryClientProvider>,
  );
  return { calls, onClose };
}

const list = (name: string) => screen.findByRole('list', { name });
const button = (name: string) => screen.findByRole<HTMLButtonElement>('button', { name });

describe('RepairDialog', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('shows what each object is made from, and repairs only after a confirmation', async () => {
    const bodies: unknown[] = [];
    const { calls } = show({
      [`GET ${repair}`]: () =>
        json({ index: 'Repairable', objects: [commit, root, lostFile], skippedFiles: 0 }),
      [`POST ${repair}`]: async (request) => {
        bodies.push(await request.json());
        return json(
          resultOf({
            isIndexRepaired: true,
            restored: [commit, root],
            lost: [lostFile],
            left: { index: 'Whole', objects: [{ ...lostFile, isMissing: true }], skippedFiles: 0 },
          }),
        );
      },
    });

    const restorable = within(await list('Can be restored')).getAllByRole('listitem');
    expect(restorable.map((item) => item.textContent)).toEqual([
      'Commitc1c1c1c Add a retry limitfrom the reflog',
      'Folderthe top folderfrom your folder',
    ]);
    expect((await list('Cannot be restored')).textContent).toContain('src/app.ts');
    expect(screen.getByRole('dialog').textContent).toContain('git fetch --refetch');
    expect(calls).toEqual([`GET ${repair}`]);

    fireEvent.click(await button('Repair'));

    expect(await screen.findByRole('heading', { name: 'Not everything could be repaired' })).toBeDefined();
    expect(bodies).toEqual([{ index: true, objects: [commit.id, root.id, lostFile.id] }]);
    expect((await list('Restored')).textContent).toContain('Add a retry limit');
    expect((await list('Not restored')).textContent).toContain('src/app.ts');
    expect(screen.queryByRole('list', { name: 'Found meanwhile' })).toBeNull();
    expect(screen.getByRole('dialog').textContent).toContain('/state/repairs/20260102-100000-abcd');
    expect(screen.queryByRole('button', { name: 'Look again' })).toBeNull();
  });

  it('brings the damaged index back', async () => {
    const undone: unknown[] = [];
    show({
      [`GET ${repair}`]: () => json({ index: 'Repairable', objects: [], skippedFiles: 0 }),
      [`POST ${repair}`]: () => json(resultOf({ isIndexRepaired: true })),
      [`POST ${repair}/undo`]: async (request) => {
        undone.push(await request.json());
        return new Response(null, { status: 204 });
      },
    });

    fireEvent.click(await button('Repair'));
    expect(await screen.findByRole('heading', { name: 'The repository is repaired' })).toBeDefined();
    const notice = screen.getByRole('region', { name: 'Repaired' });
    expect(notice.textContent).toContain('What was staged is not staged now');

    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Undo' }));

    expect(await button('Repair')).toBeDefined();
    expect(undone).toEqual([{ id: '20260102-100000-abcd' }]);
    expect(screen.queryByRole('region', { name: 'Repaired' })).toBeNull();
  });

  it('goes on with what the first repair led to', async () => {
    const plans: RepairPlan[] = [
      { index: 'HeadUnreadable', objects: [commit], skippedFiles: 0 },
      { index: 'Repairable', objects: [], skippedFiles: 0 },
    ];
    show({
      [`GET ${repair}`]: () => json(plans.shift()),
      [`POST ${repair}`]: () =>
        json(resultOf({ restored: [commit], left: { index: 'Repairable', objects: [], skippedFiles: 0 } })),
    });

    fireEvent.click(await button('Repair'));
    expect(await screen.findByText('What was restored leads to more that can be repaired.')).toBeDefined();
    fireEvent.click(await button('Look again'));

    expect((await button('Repair')).disabled).toBe(false);
    expect(screen.queryByRole('list', { name: 'Can be restored' })).toBeNull();
    expect(screen.getByRole('dialog').textContent).toContain('Burl writes it again from the last commit');
  });

  it('asks to look again when something else is damaged now', async () => {
    const plans: RepairPlan[] = [
      { index: 'Whole', objects: [commit], skippedFiles: 0 },
      { index: 'Whole', objects: [commit, root], skippedFiles: 0 },
    ];
    show({
      [`GET ${repair}`]: () => json(plans.shift()),
      [`POST ${repair}`]: () => problem(409, 'repair-outdated', 'Something else is damaged now.'),
    });

    fireEvent.click(await button('Repair'));
    expect((await screen.findByRole('alert')).textContent).toContain('Something else is damaged now.');
    expect(screen.queryByRole('button', { name: 'Repair' })).toBeNull();
    fireEvent.click(await button('Look again'));

    expect(await screen.findByText('the top folder')).toBeDefined();
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('does not offer to repair what nothing can bring back', async () => {
    show({
      [`GET ${repair}`]: () =>
        json({ index: 'OperationInProgress', objects: [{ ...lostFile, isMissing: true }], skippedFiles: 0 }),
    });

    expect((await button('Repair')).disabled).toBe(true);
    expect(screen.getByRole('dialog').textContent).toContain('its conflicts were only in the index');
  });

  it('names the repository that a damaged object is borrowed from', async () => {
    const borrowed = { ...lostFile, isMissing: true, borrowedFrom: '/work/shared/.git/objects' };
    show({ [`GET ${repair}`]: () => json({ index: 'Whole', objects: [borrowed], skippedFiles: 0 }) });

    expect((await list('Cannot be restored')).textContent).toBe('Filesrc/app.tsborrowed');
    expect((await button('Repair')).disabled).toBe(true);
    const { textContent } = screen.getByRole('dialog');
    expect(textContent).toContain('damaged in /work/shared/.git/objects, which this repository uses too');
    expect(textContent).not.toContain('git fetch --refetch');
  });

  it('says why an object in a damaged pack cannot be restored', async () => {
    const packed = { ...lostFile, isInDamagedPack: true };
    show({ [`GET ${repair}`]: () => json({ index: 'Whole', objects: [packed], skippedFiles: 0 }) });

    expect((await list('Cannot be restored')).textContent).toBe('Filesrc/app.tsin a pack');
    const { textContent } = screen.getByRole('dialog');
    expect(textContent).toContain('git does not store them again');
    expect(textContent).not.toContain('Nothing on this computer');
  });

  it('says that files were left out, which can have the content', async () => {
    const plans: RepairPlan[] = [
      { index: 'Whole', objects: [lostFile], skippedFiles: 1 },
      { index: 'Whole', objects: [lostFile], skippedFiles: 25_000 },
      { index: 'Whole', objects: [commit], skippedFiles: 3 },
    ];
    show({ [`GET ${repair}`]: () => json(plans.shift()) });
    expect(await screen.findByText(/has not looked at one of your files/)).toBeTruthy();
    cleanup();

    show({ [`GET ${repair}`]: () => json(plans.shift()) });
    expect(await screen.findByText(/has not looked at 25\D?000 of your files/)).toBeTruthy();
    cleanup();

    show({ [`GET ${repair}`]: () => json(plans.shift()) });
    expect(await screen.findByText('Can be restored (1)')).toBeTruthy();
    expect(screen.queryByText(/has not looked at/)).toBeNull();
  });

  it('says what only the damaged index knew', async () => {
    show({
      [`GET ${repair}`]: () => json({ index: 'Repairable', objects: [], skippedFiles: 0 }),
      [`POST ${repair}`]: () => json(resultOf({ isIndexRepaired: true, problem: 'The file is in use.' })),
    });

    expect((await screen.findByText(/^The index, which holds/)).textContent).toContain('look for <<<<<<<');
    fireEvent.click(await button('Repair'));

    expect((await screen.findByText(/^The index is written again/)).textContent).toContain('skip-worktree');
    expect(screen.getByRole('dialog').textContent).toContain(
      'Not everything could be done:The file is in use.',
    );
  });

  it('checks a whole repository on request', async () => {
    const answers = [
      { isWhole: false, problems: ['missing blob 0a0a'], count: 3 },
      { isWhole: true, problems: [], count: 0 },
    ];
    const { calls } = show({
      [`GET ${repair}`]: () => json(whole),
      [`POST ${repair}/check`]: () => json(answers.shift()),
    });

    expect(await screen.findByText(/^No damaged files were found/)).toBeDefined();
    expect(screen.queryByRole('button', { name: 'Repair' })).toBeNull();
    expect(calls).toEqual([`GET ${repair}`]);
    fireEvent.click(await button('Check everything'));

    expect(await screen.findByText(/missing blob 0a0a\s+and 2 more/)).toBeDefined();
  });

  it('asks for the branch first when HEAD is damaged, and then looks at the rest', async () => {
    const choices: HeadChoices = {
      branch: 'main',
      commit: null,
      branches: ['main', 'topic'],
      isInTables: false,
    };
    const answers = [
      () =>
        problem(409, 'head-damaged', 'The file HEAD is damaged.', { repositoryPath: '/work/app', choices }),
      () => json(whole),
    ];
    const bodies: unknown[] = [];
    const { onClose } = show({
      [`GET ${repair}`]: () => answers.shift()?.() ?? json(whole),
      'POST /api/repos/repair-head': async (request) => {
        bodies.push(await request.json());
        return json({ id: '20260102-100000-head' });
      },
    });

    const field = await screen.findByRole<HTMLSelectElement>('combobox', { name: 'Checked out' });
    expect(field.value).toBe('main');
    fireEvent.change(field, { target: { value: 'topic' } });
    fireEvent.click(await button('Repair'));

    expect(await screen.findByText(/^No damaged files were found/)).toBeDefined();
    expect(bodies).toEqual([{ path: '/work/app', branch: 'topic', commit: null }]);
    expect(screen.getByRole('region', { name: 'Repaired' }).textContent).toContain('the branch topic');
    expect(onClose).not.toHaveBeenCalled();
  });

  it('cannot be closed while it repairs', async () => {
    let answer: (response: Response) => void = () => undefined;
    const { onClose } = show({
      [`GET ${repair}`]: () => json({ index: 'Whole', objects: [commit], skippedFiles: 0 }),
      [`POST ${repair}`]: () =>
        new Promise<Response>((resolve) => {
          answer = resolve;
        }),
    });

    fireEvent.click(await button('Repair'));
    expect((await button('Cancel')).disabled).toBe(true);
    fireEvent.keyDown(screen.getByRole('dialog'), { key: 'Escape' });
    expect(onClose).not.toHaveBeenCalled();

    answer(json(resultOf({ restored: [commit] })));
    await waitFor(async () => {
      expect((await button('Close')).disabled).toBe(false);
    });
    fireEvent.click(await button('Close'));
    expect(onClose).toHaveBeenCalledOnce();
  });
});
