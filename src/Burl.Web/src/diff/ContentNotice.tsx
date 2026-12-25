import type { FileContent } from '../api/repositories';
import { describeContent } from './contentDescription';
import { ImageContent } from './ImageContent';

function LoadAnyway({ onLoad }: { onLoad: () => void }) {
  return (
    <button
      type="button"
      className="h-7 rounded-ui border border-border bg-panel-2 px-3 hover:bg-hover"
      onClick={onLoad}
    >
      Load anyway
    </button>
  );
}

/** Side by side description of two non-text sides, with "load anyway" for large files. */
export function ContentNotice({
  old,
  current,
  labels,
  onLoadFull,
}: {
  old: FileContent | null;
  current: FileContent | null;
  labels: [string, string];
  onLoadFull: () => void;
}) {
  const tooLarge = old?.kind === 'TooLarge' || current?.kind === 'TooLarge';
  return (
    <div className="flex flex-1 flex-col items-center justify-center gap-3 bg-bg p-6 text-center">
      <dl className="grid grid-cols-[auto_auto] gap-x-4 gap-y-1 text-left">
        <dt className="text-muted">{labels[0]}</dt>
        <dd>{describeContent(old)}</dd>
        <dt className="text-muted">{labels[1]}</dt>
        <dd>{describeContent(current)}</dd>
      </dl>
      {tooLarge && <LoadAnyway onLoad={onLoadFull} />}
    </div>
  );
}

/** Old and new image next to each other (Changes: "Images compared side by side"). */
export function ImageCompare({
  old,
  current,
  labels,
  onLoadFull,
}: {
  old: FileContent | null;
  current: FileContent | null;
  labels: [string, string];
  onLoadFull: () => void;
}) {
  const image = (content: FileContent | null, label: string) => (
    <figure className="flex min-w-0 flex-1 flex-col items-center gap-2 p-4">
      <figcaption className="text-small text-muted">
        {label} · {describeContent(content)}
      </figcaption>
      {content?.kind === 'Image' && <ImageContent content={content} alt={label} />}
      {content?.kind === 'Text' && (
        <pre className="max-w-full overflow-auto font-mono text-small">{content.text}</pre>
      )}
      {content?.kind === 'TooLarge' && <LoadAnyway onLoad={onLoadFull} />}
    </figure>
  );
  return (
    <div className="flex min-h-0 flex-1 divide-x divide-border overflow-auto bg-bg">
      {image(old, labels[0])}
      {image(current, labels[1])}
    </div>
  );
}
