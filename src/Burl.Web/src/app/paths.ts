/** Display name of a repository: the last segment of its directory. */
export function repositoryName(directory: string): string {
  const trimmed = directory.replace(/[\\/]+$/, '');
  const name = trimmed.split(/[\\/]/).pop();
  return name === undefined || name === '' ? directory : name;
}

/** The host of a server written as `[user@]host[:port]` (an IPv6 address in brackets). */
export function hostOf(server: string): string {
  const host = server.slice(server.lastIndexOf('@') + 1);
  return host.startsWith('[') ? host.slice(0, host.indexOf(']') + 1) : host.replace(/:\d+$/, '');
}

/** The name of an open repository in tabs and lists: its folder, and the host for one on a server. */
export function repositoryTitle(repository: {
  workingTree: string | null;
  gitDirectory: string;
  remote: string | null;
}): string {
  const name = repositoryName(repository.workingTree ?? repository.gitDirectory);
  return repository.remote === null ? name : `${name} on ${hostOf(repository.remote)}`;
}

/**
 * Local paths from a drag and drop: the `text/uri-list` that file managers provide with file:// URIs.
 * Returns an empty list when the drop carries no file URI (WebView2 and Chromium do not expose dropped paths).
 */
export function droppedPaths(uriList: string): string[] {
  return uriList
    .split(/\r?\n/)
    .map((line) => line.trim())
    .filter((line) => line !== '' && !line.startsWith('#'))
    .flatMap((line) => {
      try {
        const url = new URL(line);
        if (url.protocol !== 'file:') {
          return [];
        }
        const path = decodeURIComponent(url.pathname);
        // file:///C:/dir → C:/dir on Windows.
        return [/^\/[A-Za-z]:\//.test(path) ? path.slice(1) : path];
      } catch {
        return [];
      }
    });
}
