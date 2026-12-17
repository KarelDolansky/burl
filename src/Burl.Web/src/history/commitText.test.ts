import { describe, expect, it } from 'vitest';
import { describeSignature, splitMessage } from './commitText';

describe('splitMessage', () => {
  it('splits the subject paragraph from the body', () => {
    expect(splitMessage('Fix the parser\r\n\r\nIt failed on renames.\n\nSigned-off-by: Alice\n')).toEqual({
      subject: 'Fix the parser',
      body: 'It failed on renames.\n\nSigned-off-by: Alice',
    });
  });

  it('joins a subject that wraps over several lines', () => {
    expect(splitMessage('Fix the parser\nfor renamed files')).toEqual({
      subject: 'Fix the parser for renamed files',
      body: '',
    });
  });
});

describe('describeSignature', () => {
  it('describes each result of the check', () => {
    expect(describeSignature({ status: 'None', signer: null })).toBeNull();
    expect(describeSignature({ status: 'Good', signer: 'Alice Example' })).toEqual({
      text: 'Good signature by Alice Example',
      good: true,
    });
    expect(describeSignature({ status: 'Bad', signer: null })).toEqual({
      text: 'Bad signature',
      good: false,
    });
    expect(describeSignature({ status: 'CannotCheck', signer: null })?.good).toBe(false);
  });
});
