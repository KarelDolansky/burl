import { useQuery } from '@tanstack/react-query';
import { fetchEncodings, type EncodingSource } from '../api/encodings';
import { queryKeys } from '../api/queryKeys';
import type { FileContent } from '../api/repositories';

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
  const primary = decoded(current) ?? decoded(old);
  const other = primary === decoded(current) ? decoded(old) : null;
  if (primary === null) {
    return null;
  }

  const shown = primary.encoding ?? '';
  const names = (encodings.data ?? []).map((choice) => choice.name);
  const options = names.includes(shown) ? names : [shown, ...names];
  const source = primary.encodingSource ?? null;
  const title = [
    `Encoding: ${shown}`,
    source === null ? null : sourceText[source],
    primary.hasByteOrderMark ? 'with byte order mark' : null,
  ]
    .filter((part) => part !== null)
    .join(', ');

  return (
    <span className="flex items-center gap-1 text-small text-muted">
      <select
        aria-label="Encoding"
        title={title}
        className="h-6 rounded-ui border border-border bg-bg px-1 text-small text-text"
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
      {primary.hasByteOrderMark && <span title="The file starts with a byte order mark">BOM</span>}
      {other !== null && other.encoding !== primary.encoding && (
        <span title="Encoding of the old side">old: {other.encoding}</span>
      )}
    </span>
  );
}
