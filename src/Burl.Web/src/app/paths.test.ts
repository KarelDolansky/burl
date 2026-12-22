import { describe, expect, it } from 'vitest';
import { droppedPaths, hostOf, repositoryName, repositoryTitle, serverOf } from './paths';

describe('repositoryName', () => {
  it('is the last segment on either separator', () => {
    expect(repositoryName('/home/alice/projects/burl')).toBe('burl');
    expect(repositoryName('C:\\Users\\Alice\\repo\\')).toBe('repo');
    expect(repositoryName('/')).toBe('/');
  });
});

describe('repositoryTitle', () => {
  it('adds the host of a repository on a server', () => {
    const local = { workingTree: '/home/alice/app', gitDirectory: '/home/alice/app/.git', remote: null };
    expect(repositoryTitle(local)).toBe('app');
    expect(repositoryTitle({ ...local, remote: 'alice@server.test:2222' })).toBe('app on server.test');
    expect(repositoryTitle({ workingTree: null, gitDirectory: '/srv/app.git', remote: 'server.test' })).toBe(
      'app.git on server.test',
    );
  });

  it('keeps an IPv6 address in brackets', () => {
    expect(hostOf('alice@[fe80::1]:22')).toBe('[fe80::1]');
    expect(hostOf('[fe80::1]')).toBe('[fe80::1]');
  });
});

describe('serverOf', () => {
  it('is the server and the location prefix of a location on a server', () => {
    expect(serverOf('ssh://alice@server.test:2222/srv/app')).toEqual({
      server: 'alice@server.test:2222',
      prefix: 'ssh://alice@server.test:2222/',
    });
    expect(serverOf('ssh://[fe80::1]/~/app')).toEqual({ server: '[fe80::1]', prefix: 'ssh://[fe80::1]/' });
  });

  it('is null for a local path', () => {
    expect(serverOf('/home/alice/app')).toBeNull();
    expect(serverOf('C:\\work\\app')).toBeNull();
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
