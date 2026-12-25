import { useQuery } from '@tanstack/react-query';
import { useGitHub } from '../github/useGitHub';
import { useMemo, useState } from 'react';
import { useNavigate } from 'react-router';
import { queryKeys } from '../api/queryKeys';
import { fetchFile } from '../api/repositories';
import { usePreferences } from '../app/usePreferences';
import { describeContent } from '../diff/contentDescription';
import { gitLines } from '../diff/gitLines';
import { useCommand } from '../keyboard/useCommand';
import { ContextMenu, type MenuAction } from '../ui/ContextMenu';
import { DismissibleError } from '../ui/DismissibleError';
import { ErrorMessage } from '../ui/ErrorMessage';
import { Toggle } from '../ui/Toggle';
import type { AnnotateActions } from './AnnotatedText';
import { ageOf, annotate, previousStep, type AnnotateStep } from './annotations';
import { gitRange, type LineRange } from './selectionLines';
import { useBlame } from './useBlame';
import { editorViews } from '../app/editorViews';

const AnnotatedText = editorViews.annotatedText.View;

/** The number of lines as git counts them: a last line without a newline counts, an empty text has none. */
function lineCountOf(text: string): number {
  if (text === '') {
    return 0;
  }
  const breaks = text.split('\n').length - 1;
  return text.endsWith('\n') ? breaks : breaks + 1;
}

const buttonClass =
  'h-6 rounded-ui border border-border bg-bg px-2 text-small hover:bg-hover disabled:opacity-50';

/**
 * Annotate (section 5): the file at a commit with who last changed each line, filled in while git blame runs. Steps
 * to previous revisions are walked with the Back and Forward buttons or `Alt+Left` / `Alt+Right`.
 */
export function AnnotateView({
  repoId,
  commit,
  path,
  line,
  canGoBack,
  canGoForward,
  onStep,
  onBack,
  onForward,
  onSelectLines,
  onShowSelectionHistory,
}: {
  repoId: string;
  commit: string;
  path: string;
  /** The line to keep in view. */
  line: number | null;
  canGoBack: boolean;
  canGoForward: boolean;
  /** Annotates another revision of the line (a new step). */
  onStep: (step: AnnotateStep) => void;
  onBack: () => void;
  onForward: () => void;
  onSelectLines: (range: LineRange) => void;
  onShowSelectionHistory: () => void;
}) {
  const navigate = useNavigate();
  const { preferences, update } = usePreferences();
  const [menu, setMenu] = useState<{ line: number; x: number; y: number } | null>(null);
  const gitHub = useGitHub(repoId);
  const content = useQuery({
    queryKey: queryKeys.file(repoId, commit, path, false, null),
    queryFn: ({ signal }) => fetchFile(repoId, commit, path, {}, signal),
    staleTime: Number.POSITIVE_INFINITY,
  });
  const blame = useBlame(repoId, commit, path);
  const inLfs = content.data?.lfs != null;
  const text = content.data?.kind === 'Text' && !inLfs ? (content.data.text ?? '') : null;
  const lineCount = text === null ? 0 : lineCountOf(text);
  const numbers = useMemo(() => gitLines(text ?? ''), [text]);
  const annotations = useMemo(
    () => annotate(blame.chunks, lineCount, numbers),
    [blame.chunks, lineCount, numbers],
  );
  const ages = useMemo(() => ageOf(annotations.commits), [annotations.commits]);
  const annotated = annotations.lines.filter((annotation) => annotation !== undefined).length;
  const columns = {
    author: preferences?.annotateAuthor ?? true,
    date: preferences?.annotateDate ?? true,
    commit: preferences?.annotateCommit ?? false,
  };

  useCommand('navigation.back', onBack, canGoBack);
  useCommand('navigation.forward', onForward, canGoForward);

  const at = (target: number) => {
    const annotation = annotations.lines[target - 1];
    return annotation === undefined
      ? null
      : { annotation, commit: annotations.commits.get(annotation.commitId) };
  };

  const actions: AnnotateActions = {
    openCommit: (commitId) => {
      void navigate(`/repo/${repoId}/history?commit=${commitId}`);
    },
    showMenu: (target, position) => {
      setMenu({ line: target, ...position });
    },
    annotatePrevious: (target) => {
      const found = at(target);
      const step = found === null ? null : previousStep(found.annotation, found.commit);
      if (step !== null) {
        onStep(step);
      }
    },
    showDiff: (target) => {
      const found = at(target);
      if (found !== null) {
        const search = new URLSearchParams({
          commit: found.annotation.commitId,
          file: found.annotation.sourcePath,
        });
        void navigate(`/repo/${repoId}/history?${search.toString()}`);
      }
    },
    selectLines: (range) => {
      onSelectLines(gitRange(numbers, range));
    },
    showSelectionHistory: onShowSelectionHistory,
    copyCommit: (target) => {
      const found = at(target);
      if (found !== null) {
        void navigator.clipboard.writeText(found.annotation.commitId);
      }
    },
  };

  const menuActions = (target: number): MenuAction[] => {
    const found = at(target);
    const step = found === null ? null : previousStep(found.annotation, found.commit);
    return [
      ...gitHub.fileActions(commit, path, target),
      {
        label: 'Annotate previous revision',
        disabled: step === null,
        ...(step === null ? { title: 'The commit added this line; there is no older revision of it.' } : {}),
        onSelect: () => {
          actions.annotatePrevious(target);
        },
      },
      {
        label: 'Show diff',
        disabled: found === null,
        onSelect: () => {
          actions.showDiff(target);
        },
      },
      {
        label: 'Copy SHA',
        disabled: found === null,
        onSelect: () => {
          actions.copyCommit(target);
        },
      },
    ];
  };

  const error = content.error ?? (text === null ? null : blame.error);
  return (
    <section aria-label="Annotate" className="flex min-h-0 flex-1 flex-col">
      <div className="flex shrink-0 flex-wrap items-center gap-2 border-b border-border bg-panel-2 px-pad py-1">
        <button type="button" className={buttonClass} disabled={!canGoBack} onClick={onBack}>
          Back
        </button>
        <button type="button" className={buttonClass} disabled={!canGoForward} onClick={onForward}>
          Forward
        </button>
        <span className="font-mono text-small text-muted">{commit.slice(0, 7)}</span>
        <span className="flex-1" />
        {!blame.done && text !== null && (
          <span className="text-small text-muted">
            Annotating… {annotated} of {lineCount} lines
          </span>
        )}
        <Toggle
          label="Author"
          pressed={columns.author}
          onChange={(annotateAuthor) => {
            update({ annotateAuthor });
          }}
        />
        <Toggle
          label="Date"
          pressed={columns.date}
          onChange={(annotateDate) => {
            update({ annotateDate });
          }}
        />
        <Toggle
          label="Commit"
          pressed={columns.commit}
          onChange={(annotateCommit) => {
            update({ annotateCommit });
          }}
        />
      </div>
      {error !== null && (
        <div className="p-pad">
          <ErrorMessage error={error} />
        </div>
      )}
      {gitHub.failure !== null && <DismissibleError error={gitHub.failure} onDismiss={gitHub.dismiss} />}
      {content.data !== undefined && text === null && (
        <p className="p-pad text-muted">
          {inLfs
            ? 'This file is stored by Git LFS, so git does not know who changed its lines.'
            : `${describeContent(content.data)}: nothing to annotate.`}
        </p>
      )}
      {text !== null && (
        <AnnotatedText
          path={path}
          text={text}
          annotations={annotations}
          ages={ages}
          columns={columns}
          revealLine={line}
          actions={actions}
        />
      )}
      {menu !== null && (
        <ContextMenu
          x={menu.x}
          y={menu.y}
          label={`Line ${String(menu.line)}`}
          actions={menuActions(menu.line)}
          onClose={() => {
            setMenu(null);
          }}
        />
      )}
    </section>
  );
}
