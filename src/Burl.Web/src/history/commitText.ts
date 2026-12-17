import type { CommitSignature } from '../api/history';

/** The subject (first paragraph, joined to one line) and the body of a commit message. */
export function splitMessage(message: string): { subject: string; body: string } {
  const text = message.replace(/\r\n/g, '\n').trim();
  const end = text.indexOf('\n\n');
  const subject = end < 0 ? text : text.slice(0, end);
  return { subject: subject.replace(/\s*\n\s*/g, ' '), body: end < 0 ? '' : text.slice(end + 2).trim() };
}

/** What the signature check found, or null for an unsigned commit. */
export function describeSignature(signature: CommitSignature): { text: string; good: boolean } | null {
  const by = signature.signer === null ? '' : ` by ${signature.signer}`;
  switch (signature.status) {
    case 'None':
      return null;
    case 'Good':
      return { text: `Good signature${by}`, good: true };
    case 'GoodUnknownValidity':
      return { text: `Good signature${by}, validity unknown`, good: true };
    case 'GoodExpiredSignature':
      return { text: `Good signature${by}, expired`, good: false };
    case 'GoodExpiredKey':
      return { text: `Good signature${by}, made with an expired key`, good: false };
    case 'GoodRevokedKey':
      return { text: `Good signature${by}, made with a revoked key`, good: false };
    case 'Bad':
      return { text: `Bad signature${by}`, good: false };
    case 'CannotCheck':
      return { text: 'Signed, but the signature cannot be checked', good: false };
  }
}
