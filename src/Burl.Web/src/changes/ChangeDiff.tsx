import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { queryKeys } from '../api/queryKeys';
import { fetchFile, fetchHunks, type FileContent, type Hunk } from '../api/repositories';
import { usePreferences } from '../app/usePreferences';
import { DiffView } from '../diff/DiffView';
import type { Direction } from '../diff/navigation';
import { splitLines } from '../diff/unified';
import { ErrorMessage } from '../ui/ErrorMessage';
import type { ChangeItem } from './changeGroups';
import { diffSpec, type DiffSideSpec } from './diffSides';

function useSide(repoId: string, side: DiffSideSpec | null, full: boolean) {
  return useQuery({
    queryKey: queryKeys.file(repoId, side?.rev ?? '', side?.path ?? '', full),
    queryFn: () => fetchFile(repoId, side?.rev ?? '', side?.path ?? '', { full }),
    enabled: side !== null,
  });
}

function addedHunks(content: FileContent | undefined): Hunk[] {
  const lines = splitLines(content?.text ?? '').length;
  return lines === 0 ? [] : [{ oldStart: 0, oldCount: 0, newStart: 1, newCount: lines }];
}

/** Loads both sides and the hunks of a selected change and shows them in the diff viewer. */
export function ChangeDiff({
  repoId,
  item,
  hasCommits,
  entry,
  onNavigateFile,
}: {
  repoId: string;
  item: ChangeItem;
  hasCommits: boolean;
  entry: 'first' | 'last' | null;
  onNavigateFile: (direction: Direction) => boolean;
}) {
  const { preferences } = usePreferences();
  const [fullKey, setFullKey] = useState<string | null>(null);
  const full = fullKey === item.key;
  const spec = diffSpec(item, hasCommits);
  const whitespace = preferences?.whitespace ?? 'None';
  const old = useSide(repoId, spec.old, full);
  const current = useSide(repoId, spec.new, full);
  const hunks = useQuery({
    queryKey: queryKeys.hunks(repoId, spec.from, spec.to, item.path, spec.old?.path ?? null, whitespace),
    queryFn: () => fetchHunks(repoId, spec.from, spec.to, item.path, spec.old?.path ?? null, whitespace),
    enabled: spec.hunks === 'git' && preferences !== undefined,
  });

  const error = old.error ?? current.error ?? hunks.error;
  if (error !== null) {
    return (
      <div className="p-pad">
        <ErrorMessage error={error} />
      </div>
    );
  }
  const loaded =
    (spec.old === null || old.data !== undefined) &&
    (spec.new === null || current.data !== undefined) &&
    (spec.hunks === 'added' || hunks.data !== undefined);
  if (!loaded) {
    return <div className="flex flex-1 items-center justify-center bg-bg text-muted">Loading…</div>;
  }

  return (
    <DiffView
      fileKey={item.key}
      title={item.path}
      old={spec.old === null || old.data === undefined ? null : { ...spec.old, content: old.data }}
      current={
        spec.new === null || current.data === undefined ? null : { ...spec.new, content: current.data }
      }
      hunks={spec.hunks === 'added' ? addedHunks(current.data) : (hunks.data?.hunks ?? [])}
      isBinary={spec.hunks === 'git' && hunks.data?.isBinary === true}
      entry={entry}
      onNavigateFile={onNavigateFile}
      onLoadFull={() => {
        setFullKey(item.key);
      }}
    />
  );
}
