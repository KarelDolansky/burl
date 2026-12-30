/**
 * What a command asks the start page to do when it navigates there: show the folder dialog (or the path field when
 * there is none), open the closed tabs that the tab session names, or show the dialog that clones or creates a
 * repository. The start page shows the errors.
 */
export interface StartRequest {
  kind: 'pick-folder' | 'reopen' | 'clone' | 'create';
}

/** The request carried in the navigation state of `/`, or null. */
export function startRequestOf(state: unknown): StartRequest | null {
  if (typeof state !== 'object' || state === null || !('startRequest' in state)) {
    return null;
  }
  const request = state.startRequest;
  if (typeof request !== 'object' || request === null || !('kind' in request)) {
    return null;
  }
  const { kind } = request;
  return kind === 'pick-folder' || kind === 'reopen' || kind === 'clone' || kind === 'create'
    ? { kind }
    : null;
}

/** Navigation state that carries the request. */
export function startState(request: StartRequest): { startRequest: StartRequest } {
  return { startRequest: request };
}
