/**
 * What a command asks the start page to do when it navigates there: show the folder dialog (or the path field when
 * there is none), or open a repository again in a view. The start page shows the errors of both.
 */
export type StartRequest =
  { kind: 'pick-folder' } | { kind: 'reopen'; path: string; view: string | undefined };

/** The request carried in the navigation state of `/`, or null. */
export function startRequestOf(state: unknown): StartRequest | null {
  if (typeof state !== 'object' || state === null || !('startRequest' in state)) {
    return null;
  }
  const request = state.startRequest;
  if (typeof request !== 'object' || request === null || !('kind' in request)) {
    return null;
  }
  if (request.kind === 'pick-folder') {
    return { kind: 'pick-folder' };
  }
  if (request.kind === 'reopen' && 'path' in request && typeof request.path === 'string') {
    const view = 'view' in request && typeof request.view === 'string' ? request.view : undefined;
    return { kind: 'reopen', path: request.path, view };
  }
  return null;
}

/** Navigation state that carries the request. */
export function startState(request: StartRequest): { startRequest: StartRequest } {
  return { startRequest: request };
}
