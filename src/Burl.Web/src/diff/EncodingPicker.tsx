import { useQuery } from '@tanstack/react-query';
import { fetchEncodings, type EncodingSource } from '../api/encodings';
import { queryKeys } from '../api/queryKeys';
import type { FileContent } from '../api/repositories';
import { OptionRow } from './OptionRow';

const sourceText: Record<EncodingSource, string> = {
  ByteOrderMark: 'detected from the byte order mark',
  WorkingTreeEncodingAttribute: 'from the working-tree-encoding attribute',
  Utf8: 'detected as valid UTF-8',
  Fallback: 'not valid UTF-8, decoded with the fallback encoding',
  RequestedByUser: 'picked for this file',
};

const detect = '';

function decoded(content: FileContent | null): FileContent | null {
  return content?.kind === 'Text' && content.encoding !== undefined && content.encoding !== null
    ? content
    : null;
}

/** The side whose encoding is shown and picked, and the other one when it is another text. */
function encodingSides(old: FileContent | null, current: FileContent | null) {
  const primary = decoded(current) ?? decoded(old);
  return { primary, other: primary === decoded(current) ? decoded(old) : null };
}

function describeEncoding(content: FileContent): string {
  const source = content.encodingSource ?? null;
  return [
    `Encoding: ${content.encoding ?? ''}`,
    source === null ? null : sourceText[source],
    content.hasByteOrderMark ? 'with byte order mark' : null,
  ]
    .filter((part) => part !== null)
    .join(', ');
}

/** Names the encoding of a file that is not plain UTF-8 on both sides; renders nothing for one that is. */
export function EncodingNote({ old, current }: { old: FileContent | null; current: FileContent | null }) {
  const { primary, other } = encodingSides(old, current);
  if (primary === null) {
    return null;
  }
  const otherDiffers = other !== null && other.encoding !== primary.encoding;
  if (primary.encoding === 'utf-8' && !primary.hasByteOrderMark && !otherDiffers) {
    return null;
  }
  return (
    <span
      className="rounded-full border border-border bg-panel px-1.5 text-small text-muted"
      title={
        otherDiffers
          ? `${describeEncoding(primary)}. Old side: ${other.encoding ?? ''}`
          : describeEncoding(primary)
      }
    >
      {otherDiffers ? `${other.encoding ?? ''} → ` : ''}
      {primary.encoding}
      {primary.hasByteOrderMark ? ' BOM' : ''}
    </span>
  );
}

/** Shows the encoding a text file was decoded with and lets the user pick another one for it (4.8). */
export function EncodingPicker({
  old,
  current,
  picked,
  onPick,
}: {
  old: FileContent | null;
  current: FileContent | null;
  picked: string | null;
  onPick: (encoding: string | null) => void;
}) {
  const encodings = useQuery({ queryKey: queryKeys.encodings, queryFn: fetchEncodings, staleTime: Infinity });
  const { primary } = encodingSides(old, current);
  if (primary === null) {
    return null;
  }

  const shown = primary.encoding ?? '';
  const names = (encodings.data ?? []).map((choice) => choice.name);
  const options = names.includes(shown) ? names : [shown, ...names];

  return (
    <OptionRow label="Encoding">
      <select
        aria-label="Encoding"
        title={describeEncoding(primary)}
        className="h-6 min-w-0 flex-1 rounded-ui border border-border bg-bg px-1 text-small"
        value={picked ?? shown}
        onChange={(event) => {
          onPick(event.target.value === detect ? null : event.target.value);
        }}
      >
        {picked !== null && <option value={detect}>Detect automatically</option>}
        {options.map((name) => (
          <option key={name} value={name}>
            {name}
          </option>
        ))}
      </select>
    </OptionRow>
  );
}
