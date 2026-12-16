import { describe, expect, it } from 'vitest';
import { droppedPaths, repositoryName } from './paths';

describe('repositoryName', () => {
  it('is the last segment on either separator', () => {
    expect(repositoryName('/home/alice/projects/burl')).toBe('burl');
    expect(repositoryName('C:\\Users\\Alice\\repo\\')).toBe('repo');
    expect(repositoryName('/')).toBe('/');
  });
});

describe('droppedPaths', () => {
  it('decodes file URIs and skips comments and other schemes', () => {
    const list =
      '# dragged\r\nfile:///home/alice/my%20repo\r\nhttps://example.com/x\r\nfile:///C:/work/repo\r\n';

    expect(droppedPaths(list)).toEqual(['/home/alice/my repo', 'C:/work/repo']);
  });

  it('is empty when nothing usable was dropped', () => {
    expect(droppedPaths('')).toEqual([]);
    expect(droppedPaths('not a url')).toEqual([]);
  });
});
