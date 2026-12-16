import { describe, expect, it } from 'vitest';
import { languageForPath } from './languages';

const languages = [
  { id: 'typescript', extensions: ['.ts', '.tsx'] },
  { id: 'declaration', extensions: ['.d.ts'] },
  { id: 'dockerfile', extensions: ['.dockerfile'], filenames: ['Dockerfile'] },
  { id: 'csharp', extensions: ['.cs', '.CSX'] },
];

describe('languageForPath', () => {
  it('matches file names, then the longest extension, ignoring case', () => {
    expect(languageForPath('build/Dockerfile', languages)).toBe('dockerfile');
    expect(languageForPath('src/types.d.ts', languages)).toBe('declaration');
    expect(languageForPath('src/App.TSX', languages)).toBe('typescript');
    expect(languageForPath('script.csx', languages)).toBe('csharp');
  });

  it('is plaintext for unknown names and for a bare extension as the name', () => {
    expect(languageForPath('notes.unknown', languages)).toBe('plaintext');
    expect(languageForPath('.ts', languages)).toBe('plaintext');
  });
});
