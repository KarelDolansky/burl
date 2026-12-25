import type { FileContent } from '../api/repositories';

export function formatSize(bytes: number): string {
  if (bytes < 1024) {
    return `${String(bytes)} bytes`;
  }
  const units = ['KB', 'MB', 'GB'];
  let value = bytes / 1024;
  let unit = 0;
  while (value >= 1024 && unit < units.length - 1) {
    value /= 1024;
    unit += 1;
  }
  return `${value.toFixed(value < 10 ? 1 : 0)} ${units[unit] ?? 'GB'}`;
}

/** Whether a side is shown as text; a missing one is an empty text. */
export function isShownAsText(content: FileContent | undefined): boolean {
  return content === undefined || content.kind === 'Text' || content.kind === 'Missing';
}

/** Why a side shows no text: binary, too large, a submodule, LFS object or blob not downloaded, or absent. */
export function describeContent(content: FileContent | null): string {
  if (content === null) {
    return 'Does not exist on this side';
  }
  switch (content.kind) {
    case 'Text':
      return `Text, ${formatSize(content.size)}`;
    case 'Binary':
      return `Binary file, ${formatSize(content.size)}`;
    case 'Image':
      return `Image (${content.mediaType ?? 'unknown type'}), ${formatSize(content.size)}`;
    case 'TooLarge':
      return `Large file, ${formatSize(content.size)}`;
    case 'LfsObjectMissing':
      return `Git LFS object, not downloaded (${content.lfs?.oid.slice(0, 12) ?? ''}…, ${formatSize(content.size)})`;
    case 'NotDownloaded':
      return 'Not downloaded (partial clone)';
    case 'Submodule':
      return `Submodule at commit ${content.submoduleCommit ?? ''}`;
    case 'Missing':
      return 'Does not exist on this side';
  }
}
