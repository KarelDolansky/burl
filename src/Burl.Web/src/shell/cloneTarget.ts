/** The folder name git gives a clone: the last segment of the URL or path, without `.git`. */
export function cloneNameOf(source: string): string {
  const path = source
    .trim()
    .replace(/[\\/]+$/, '')
    .replace(/[\\/]\.git$/, '');
  return (path.split(/[\\/:]/).pop() ?? '').replace(/\.git$/, '');
}

/** The folder a local repository is in; null for a repository on a server or a path without a parent. */
export function parentFolderOf(location: string): string | null {
  if (location.startsWith('ssh://')) {
    return null;
  }
  const path = location.replace(/(?<=[^\\/:])[\\/]+$/, '');
  const separator = Math.max(path.lastIndexOf('/'), path.lastIndexOf('\\'));
  if (separator < 0 || separator === path.length - 1) {
    return null;
  }
  const parent = path.slice(0, separator);
  // The root keeps its separator: `/`, `C:\`.
  return parent === '' || /^[A-Za-z]:$/.test(parent) ? path.slice(0, separator + 1) : parent;
}

/** `folder` and `name` joined with the separator the folder is written with. */
export function joinPath(folder: string, name: string): string {
  if (/[\\/]$/.test(folder)) {
    return folder + name;
  }
  return `${folder}${folder.includes('\\') ? '\\' : '/'}${name}`;
}
