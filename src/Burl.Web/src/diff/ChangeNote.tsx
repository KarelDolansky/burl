import type { LineEndingChange, ModeChange } from '../api/repositories';

const lineEndingNames: Record<LineEndingChange['old'], string> = {
  Lf: 'LF',
  CrLf: 'CRLF',
  Cr: 'CR',
  Mixed: 'mixed',
};

function fileType(mode: string): string {
  return mode.startsWith('12') ? 'symbolic link' : mode.startsWith('16') ? 'submodule' : 'file';
}

function describeMode({ old, new: current }: ModeChange): string {
  const [from, to] = [fileType(old), fileType(current)];
  if (from !== to) {
    return `${from} → ${to}`;
  }
  return current.endsWith('755') ? 'now executable' : 'no longer executable';
}

function Note({ title, children }: { title: string; children: string }) {
  return (
    <span
      className="rounded-full border border-border bg-panel px-1.5 text-small whitespace-nowrap text-muted"
      title={title}
    >
      {children}
    </span>
  );
}

/** Names the changes of a file that its shown lines do not tell: its mode and its line endings. */
export function ChangeNote({
  mode,
  lineEndings,
}: {
  mode: ModeChange | null;
  lineEndings: LineEndingChange | null;
}) {
  const endings =
    lineEndings === null ? '' : `${lineEndingNames[lineEndings.old]} → ${lineEndingNames[lineEndings.new]}`;
  return (
    <>
      {mode !== null && (
        <Note title={`File mode changed: ${mode.old} → ${mode.new}`}>{describeMode(mode)}</Note>
      )}
      {lineEndings !== null && (
        <Note
          title={
            lineEndings.only
              ? `Only the line endings changed: ${endings}. The text of the lines is the same.`
              : `Line endings of changed lines: ${endings}`
          }
        >
          {lineEndings.only ? `only line endings: ${endings}` : endings}
        </Note>
      )}
    </>
  );
}
