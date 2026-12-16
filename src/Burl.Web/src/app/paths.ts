/** Display name of a repository: the last segment of its directory. */
export function repositoryName(directory: string): string {
  const trimmed = directory.replace(/[\\/]+$/, '');
  const name = trimmed.split(/[\\/]/).pop();
  return name === undefined || name === '' ? directory : name;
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
