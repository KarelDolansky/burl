import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { FakeEventSource } from '../test/fakeEventSource';
import { json, mockApi, problem, type Handler } from '../test/mockApi';
import { defaultPreferences } from '../test/preferences';
import { CloneDialog } from './CloneDialog';

const settings = {
  preferences: defaultPreferences,
  recentRepositories: [
    { path: 'ssh://example.com/srv/tools', name: 'tools', exists: true },
    { path: '/home/alice/projects/example', name: 'example', exists: true },
  ],
  savedRepositories: [],
  keyboardShortcuts: { overrides: {} },
};

const onCloned = vi.fn();
const onCancel = vi.fn();

function renderDialog(clone: Handler) {
  mockApi({ 'GET /api/settings': () => json(settings), 'POST /api/repos/clone': clone });
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <CloneDialog canPickFolder={false} onCloned={onCloned} onCancel={onCancel} />
    </QueryClientProvider>,
  );
}

async function startClone(source: string): Promise<FakeEventSource> {
  await screen.findByDisplayValue('/home/alice/projects');
  fireEvent.change(screen.getByLabelText('Repository'), { target: { value: source } });
  fireEvent.click(screen.getByRole('button', { name: 'Clone' }));
  await waitFor(() => {
    expect(FakeEventSource.open).toHaveLength(1);
  });
  return FakeEventSource.open[0] as FakeEventSource;
}

/** Answers only when the request is aborted. */
const untilAborted: Handler = (request) =>
  new Promise((_, reject) => {
    request.signal.addEventListener('abort', () => {
      reject(new DOMException('Aborted', 'AbortError'));
    });
  });

describe('CloneDialog', () => {
  beforeEach(() => {
    onCloned.mockReset();
    onCancel.mockReset();
  });

  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
    FakeEventSource.open.length = 0;
  });

  it('clones beside the last local repository under the name from the URL', async () => {
    const bodies: unknown[] = [];
    renderDialog(async (request) => {
      bodies.push(await request.json());
      return json({ path: '/home/alice/projects/project' });
    });

    const stream = await startClone('https://example.com/team/project.git');
    expect(screen.getByText(/^The clone goes to \/home\/alice\/projects\/project\. /)).toBeDefined();
    expect(bodies).toHaveLength(0);
    stream.emit('ready');

    await waitFor(() => {
      expect(onCloned).toHaveBeenCalledWith('/home/alice/projects/project');
    });
    expect(bodies).toEqual([
      {
        source: 'https://example.com/team/project.git',
        parentDirectory: '/home/alice/projects',
        name: 'project',
        operationId: stream.url.split('/').at(-2),
      },
    ]);
    expect(FakeEventSource.open).toHaveLength(0);
  });

  it('shows the progress, and Cancel stops the clone but keeps the dialog', async () => {
    renderDialog(untilAborted);
    const stream = await startClone('https://example.com/project.git');
    stream.emit('ready');
    stream.emit(
      'progress',
      JSON.stringify({ text: 'Receiving objects:  45% (9/20)', percent: 45, canCancel: true }),
    );

    expect(await screen.findByText(/Receiving objects/)).toBeDefined();
    expect(screen.getByRole('progressbar', { name: 'Cloning' }).getAttribute('value')).toBe('45');
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));

    await waitFor(() => {
      expect(screen.queryByRole('progressbar')).toBeNull();
    });
    expect(screen.queryByRole('alert')).toBeNull();
    expect(onCancel).not.toHaveBeenCalled();
    expect(onCloned).not.toHaveBeenCalled();

    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(onCancel).toHaveBeenCalledOnce();
  });

  it("shows git's output when the clone fails", async () => {
    renderDialog(() =>
      problem(422, 'repository-not-created', 'git could not create the repository.', {
        output: 'fatal: repository not found',
      }),
    );
    (await startClone('https://example.com/project.git')).emit('ready');

    expect((await screen.findByRole('alert')).textContent).toContain('fatal: repository not found');
    expect(onCloned).not.toHaveBeenCalled();
  });
});
