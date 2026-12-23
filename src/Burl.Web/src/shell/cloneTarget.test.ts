import { describe, expect, it } from 'vitest';
import { cloneNameOf, joinPath, parentFolderOf } from './cloneTarget';

describe('cloneNameOf', () => {
  it.each([
    ['https://example.com/team/project.git', 'project'],
    ['https://example.com/team/project/', 'project'],
    [' git@example.com:project.git ', 'project'],
    ['ssh://example.com/srv/git/project', 'project'],
    ['/srv/git/project/.git', 'project'],
    ['C:\\work\\project', 'project'],
    ['', ''],
  ])('names the clone of %s', (source, name) => {
    expect(cloneNameOf(source)).toBe(name);
  });
});

describe('parentFolderOf', () => {
  it.each([
    ['/home/alice/projects/example', '/home/alice/projects'],
    ['/home/alice/projects/example/', '/home/alice/projects'],
    ['/example', '/'],
    ['C:\\work\\example', 'C:\\work'],
    ['C:/example', 'C:/'],
    ['/', null],
    ['C:\\', null],
    ['ssh://example.com/srv/example', null],
  ])('finds the parent of %s', (location, parent) => {
    expect(parentFolderOf(location)).toBe(parent);
  });
});

describe('joinPath', () => {
  it.each([
    ['/home/alice', '/home/alice/new'],
    ['/', '/new'],
    ['C:\\work', 'C:\\work\\new'],
    ['C:\\', 'C:\\new'],
  ])('joins %s and a name', (folder, joined) => {
    expect(joinPath(folder, 'new')).toBe(joined);
  });
});
