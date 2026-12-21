import { useQuery } from '@tanstack/react-query';
import { useEffect, useId, useMemo, useRef, useState, type KeyboardEvent } from 'react';
import { fetchLog, fetchRefs } from '../api/history';
import { queryKeys } from '../api/queryKeys';
import { ErrorMessage } from '../ui/ErrorMessage';
import { pickerSections, type RevisionOption } from './revisionOptions';

const recentCommits = 50;

const dateFormat = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium' });

/** A commit chosen in the picker, with the name it was chosen by. */
export interface ChosenRevision {
  commit: string;
  label: string;
  /** What names it in a URL: the ref name, the full commit id or the expression typed in. */
  revision: string;
}

function OptionContent({ option }: { option: RevisionOption }) {
  switch (option.kind) {
    case 'ref':
      return (
        <>
          <span className="truncate">{option.ref.name}</span>
          {option.ref.isHead && <span className="shrink-0 text-small text-muted">current</span>}
          <span className="ml-auto shrink-0 font-mono text-small text-muted">
            {option.ref.commit.slice(0, 7)}
          </span>
        </>
      );
    case 'commit':
      return (
        <>
          <span className="shrink-0 font-mono text-small text-muted">{option.commit.id.slice(0, 7)}</span>
          <span className="truncate">{option.commit.subject}</span>
          <span className="ml-auto shrink-0 text-small text-muted">
            {option.commit.authorName}, {dateFormat.format(new Date(option.commit.authorDate))}
          </span>
        </>
      );
    case 'expression':
      return (
        <span className="truncate">
          Use <span className="font-mono">{option.expression}</span>
        </span>
      );
  }
}

/**
 * Modal picker of a revision: branches, remote branches, tags, recent commits, or any revision expression typed in.
 * With a path it picks the revision to compare that file with (section 5, Changes) and offers the file's recent
 * commits; without one it picks the revision whose files are shown. Enter chooses, Escape closes.
 */
export function RevisionPicker({
  repoId,
  path,
  title,
  onChoose,
  onClose,
}: {
  repoId: string;
  path: string | null;
  /** What the revision is chosen for; by default showing the files at it, or comparing `path` with it. */
  title?: string;
  onChoose: (revision: ChosenRevision) => void;
  onClose: () => void;
}) {
  const id = useId();
  const input = useRef<HTMLInputElement>(null);
  const [filter, setFilter] = useState('');
  const [active, setActive] = useState(0);
  const [resolving, setResolving] = useState(false);
  const [failure, setFailure] = useState<Error | null>(null);
  const refs = useQuery({ queryKey: queryKeys.refs(repoId), queryFn: () => fetchRefs(repoId) });
  const logQuery = path === null ? { take: recentCommits } : { path: [path], take: recentCommits };
  const log = useQuery({
    queryKey: queryKeys.log(repoId, logQuery),
    queryFn: () => fetchLog(repoId, logQuery),
  });
  const commitsTitle = path === null ? 'Recent commits' : 'Recent commits of this file';
  const sections = useMemo(
    () => pickerSections(refs.data ?? [], log.data?.commits ?? [], filter, commitsTitle),
    [refs.data, log.data, filter, commitsTitle],
  );
  const options = useMemo(() => sections.flatMap((section) => section.options), [sections]);
  const current = Math.min(active, options.length - 1);

  useEffect(() => {
    input.current?.focus();
  }, []);

  useEffect(() => {
    document.getElementById(`${id}-option-${String(current)}`)?.scrollIntoView({ block: 'nearest' });
  }, [id, current]);

  const choose = async (option: RevisionOption | undefined) => {
    if (option === undefined || resolving) {
      return;
    }
    if (option.kind === 'ref') {
      onChoose({ commit: option.ref.commit, label: option.ref.name, revision: option.ref.name });
      return;
    }
    if (option.kind === 'commit') {
      onChoose({ commit: option.commit.id, label: option.commit.id.slice(0, 7), revision: option.commit.id });
      return;
    }
    setResolving(true);
    setFailure(null);
    try {
      const page = await fetchLog(repoId, { ref: [option.expression], take: 1 });
      const commit = page.commits[0];
      if (commit === undefined) {
        setFailure(new Error(`'${option.expression}' does not name a commit.`));
      } else {
        onChoose({ commit: commit.id, label: option.expression, revision: option.expression });
      }
    } catch (error) {
      setFailure(error instanceof Error ? error : new Error(String(error)));
    } finally {
      setResolving(false);
    }
  };

  const onKeyDown = (event: KeyboardEvent) => {
    const targets: Record<string, number> = {
      ArrowDown: current + 1,
      ArrowUp: current - 1,
      PageDown: current + 10,
      PageUp: current - 10,
    };
    const target = targets[event.key];
    if (target !== undefined) {
      event.preventDefault();
      setActive(Math.max(0, Math.min(target, options.length - 1)));
    } else if (event.key === 'Enter') {
      event.preventDefault();
      void choose(options[current]);
    } else if (event.key === 'Escape') {
      event.preventDefault();
      onClose();
    }
  };

  const shownError = failure ?? refs.error ?? log.error;
  let index = 0;
  return (
    <div
      className="fixed inset-0 z-50 flex items-start justify-center bg-black/30 pt-[12vh]"
      onMouseDown={(event) => {
        if (event.target === event.currentTarget) {
          onClose();
        }
      }}
    >
      <div
        role="dialog"
        aria-modal="true"
        aria-label={
          title ??
          (path === null
            ? 'Show the files at a branch or revision'
            : `Compare ${path} with branch or revision`)
        }
        className="flex max-h-[70vh] w-[560px] max-w-[calc(100vw-2rem)] flex-col overflow-hidden rounded-ui border border-border bg-panel shadow-lg"
        onKeyDown={onKeyDown}
      >
        <div className="border-b border-border p-pad">
          <div className="mb-1 truncate text-small text-muted">
            {title !== undefined ? (
              title
            ) : path === null ? (
              'Show the files at'
            ) : (
              <>
                Compare <span className="font-mono">{path}</span> with
              </>
            )}
          </div>
          <input
            ref={input}
            role="combobox"
            aria-expanded="true"
            aria-controls={`${id}-list`}
            aria-activedescendant={options.length === 0 ? undefined : `${id}-option-${String(current)}`}
            aria-label="Branch, tag, commit or revision"
            placeholder="Branch, tag, commit or revision (HEAD~3, a1b2c3d)"
            className="w-full rounded-ui border border-border bg-bg px-2 py-1 outline-none focus-visible:border-focus"
            value={filter}
            onChange={(event) => {
              setFilter(event.target.value);
              setActive(0);
              setFailure(null);
            }}
          />
        </div>
        {shownError !== null && (
          <div className="border-b border-border p-pad">
            <ErrorMessage error={shownError} />
          </div>
        )}
        <div
          id={`${id}-list`}
          role="listbox"
          aria-label="Revisions"
          className="min-h-0 flex-1 overflow-y-auto py-1"
        >
          {(refs.isPending || log.isPending) && <p className="px-pad py-1 text-muted">Loading…</p>}
          {!refs.isPending && !log.isPending && options.length === 0 && (
            <p className="px-pad py-1 text-muted">Nothing matches.</p>
          )}
          {sections.map((section) => (
            <div key={section.title} role="group" aria-label={section.title}>
              <div
                role="presentation"
                className="px-pad pt-1 text-small font-semibold tracking-[0.04em] text-muted uppercase"
              >
                {section.title}
              </div>
              {section.options.map((option) => {
                const optionIndex = index++;
                return (
                  <div
                    key={optionIndex}
                    id={`${id}-option-${String(optionIndex)}`}
                    role="option"
                    aria-selected={optionIndex === current}
                    className={`flex h-row cursor-default items-center gap-2 px-pad ${
                      optionIndex === current ? 'bg-select' : 'hover:bg-hover'
                    }`}
                    onMouseMove={() => {
                      setActive(optionIndex);
                    }}
                    onClick={() => {
                      void choose(option);
                    }}
                  >
                    <OptionContent option={option} />
                  </div>
                );
              })}
              {section.hidden > 0 && (
                <p className="px-pad text-small text-muted">
                  {section.hidden} more. Type to narrow the list.
                </p>
              )}
            </div>
          ))}
        </div>
        {resolving && <p className="border-t border-border px-pad py-1 text-small text-muted">Resolving…</p>}
      </div>
    </div>
  );
}
