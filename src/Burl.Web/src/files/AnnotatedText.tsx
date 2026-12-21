import { useEffect, useLayoutEffect, useRef, useState, type MouseEvent } from 'react';
import type { BlameCommit } from '../api/blame';
import { useColorScheme } from '../app/useColorScheme';
import { usePreferences } from '../app/usePreferences';
import { lineHeightOf } from '../diff/editorTools';
import { createDiffModel, forgetModel, monaco } from '../diff/monaco';
import { useDiffEditor, type Editor } from '../diff/useDiffEditor';
import { monacoThemeName } from '../theme/monacoTheme';
import type { Annotations, LineAnnotation } from './annotations';
import type { LineRange } from './selectionLines';
import { useLineSelection } from './useLineSelection';

/** Which details the gutter shows for each group of lines. */
export interface AnnotateColumns {
  author: boolean;
  date: boolean;
  commit: boolean;
}

/** What the gutter and the editor's context menu do with a line. */
export interface AnnotateActions {
  openCommit: (commitId: string) => void;
  /** The gutter menu of a line at a viewport position. */
  showMenu: (line: number, position: { x: number; y: number }) => void;
  annotatePrevious: (line: number) => void;
  showDiff: (line: number) => void;
  copyCommit: (line: number) => void;
  selectLines: (range: LineRange) => void;
  showSelectionHistory: () => void;
}

const authorWidth = 14;
const dateWidth = 10;
const commitWidth = 7;

/** Gutter width in characters for the chosen columns, with room for the gaps between them. */
function gutterChars(columns: AnnotateColumns): number {
  const widths = [
    columns.author && authorWidth,
    columns.date && dateWidth,
    columns.commit && commitWidth,
  ].filter((width): width is number => width !== false);
  return widths.reduce((sum, width) => sum + width, 0) + widths.length + 1;
}

/** Tooltip of a line: subject, author, date and id of the commit that last changed it. */
function describe(commit: BlameCommit): string {
  return `${commit.summary}\n${commit.authorName} <${commit.authorEmail}>\n${commit.authorDate}\n${commit.id}`;
}

/** The lines the editor shows and where each one is drawn, as the editor scrolls. */
function useVisibleLines(editor: Editor | null): { first: number; last: number; scrollTop: number } {
  const [view, setView] = useState({ first: 1, last: 0, scrollTop: 0 });
  useEffect(() => {
    if (editor === null) {
      return undefined;
    }
    const update = () => {
      const ranges = editor.getVisibleRanges();
      setView({
        first: ranges[0]?.startLineNumber ?? 1,
        last: ranges.at(-1)?.endLineNumber ?? 0,
        scrollTop: editor.getScrollTop(),
      });
    };
    const subscriptions = [
      editor.onDidScrollChange(update),
      editor.onDidLayoutChange(update),
      editor.onDidChangeModel(update),
      editor.onDidChangeModelContent(update),
    ];
    update();
    return () => {
      subscriptions.forEach((subscription) => {
        subscription.dispose();
      });
    };
  }, [editor]);
  return view;
}

/**
 * The text of a file in a read-only editor with the annotate gutter on its left: for each group of lines from one
 * commit the chosen columns, a background that fades with the commit's age, and the commit's details on hover. A
 * click opens the commit; the context menu of the gutter and of the editor annotates the previous revision, shows
 * the diff or copies the id.
 */
export function AnnotatedText({
  path,
  text,
  annotations,
  ages,
  columns,
  revealLine,
  actions,
}: {
  path: string;
  text: string;
  annotations: Annotations;
  ages: ReadonlyMap<string, number>;
  columns: AnnotateColumns;
  /** The line to show in the middle and select when the text loads. */
  revealLine: number | null;
  actions: AnnotateActions;
}) {
  const scheme = useColorScheme();
  const { preferences } = usePreferences();
  const [editor, ref] = useDiffEditor();
  const highlight = preferences?.syntaxHighlighting ?? true;
  const view = useVisibleLines(editor);
  useLineSelection(
    editor,
    (range) => {
      actions.selectLines(range);
    },
    () => {
      actions.showSelectionHistory();
    },
  );

  useEffect(() => {
    monaco.editor.setTheme(monacoThemeName[scheme]);
  }, [scheme]);

  useEffect(() => {
    if (editor === null) {
      return undefined;
    }
    editor.updateOptions({ wordWrap: 'off', folding: false });
    const model = createDiffModel(text, path, 'annotate', highlight);
    editor.setModel(model);
    if (revealLine !== null) {
      const line = Math.min(revealLine, model.getLineCount());
      editor.setSelection(new monaco.Selection(line, 1, line, model.getLineMaxColumn(line)));
      editor.revealLineInCenter(line);
    }
    return () => {
      editor.setModel(null);
      forgetModel(model);
    };
  }, [editor, text, path, highlight, revealLine]);

  const latest = useRef(actions);
  useLayoutEffect(() => {
    latest.current = actions;
  });
  useEffect(() => {
    if (editor === null) {
      return undefined;
    }
    const cursorLine = () => editor.getPosition()?.lineNumber ?? 1;
    const added = [
      editor.addAction({
        id: 'burl.annotatePrevious',
        label: 'Annotate Previous Revision',
        contextMenuGroupId: 'annotate',
        contextMenuOrder: 1,
        run: () => {
          latest.current.annotatePrevious(cursorLine());
        },
      }),
      editor.addAction({
        id: 'burl.showDiff',
        label: 'Show Diff',
        contextMenuGroupId: 'annotate',
        contextMenuOrder: 2,
        run: () => {
          latest.current.showDiff(cursorLine());
        },
      }),
      editor.addAction({
        id: 'burl.copyCommit',
        label: 'Copy SHA',
        contextMenuGroupId: 'annotate',
        contextMenuOrder: 3,
        run: () => {
          latest.current.copyCommit(cursorLine());
        },
      }),
    ];
    return () => {
      added.forEach((action) => {
        action.dispose();
      });
    };
  }, [editor]);

  const rows: { line: number; annotation: LineAnnotation | undefined }[] = [];
  for (let line = view.first; line <= view.last; line++) {
    rows.push({ line, annotation: annotations.lines[line - 1] });
  }

  const onContextMenu = (event: MouseEvent, line: number) => {
    event.preventDefault();
    actions.showMenu(line, { x: event.clientX, y: event.clientY });
  };

  return (
    <div className="flex min-h-0 flex-1">
      <div
        role="list"
        aria-label="Annotations"
        data-testid="annotate-gutter"
        className="relative shrink-0 overflow-hidden border-r border-border bg-panel font-mono text-small"
        style={{ width: `${String(gutterChars(columns))}ch` }}
      >
        {editor !== null &&
          rows.map(({ line, annotation }) => {
            const commit =
              annotation === undefined ? undefined : annotations.commits.get(annotation.commitId);
            const age = annotation === undefined ? undefined : ages.get(annotation.commitId);
            const strength = age === undefined ? 0 : Math.round(32 - 28 * age);
            return (
              <div
                key={line}
                role="listitem"
                aria-label={
                  commit === undefined ? `Line ${String(line)}` : `Line ${String(line)}: ${commit.summary}`
                }
                data-line={line}
                title={commit === undefined ? undefined : describe(commit)}
                className={`absolute left-0 flex w-full cursor-default items-center gap-[1ch] px-[0.5ch] whitespace-nowrap ${
                  annotation?.groupStart === true && line > 1 ? 'border-t border-border' : ''
                }`}
                style={{
                  top: editor.getTopForLineNumber(line) - view.scrollTop,
                  height: lineHeightOf(editor),
                  backgroundColor: `color-mix(in srgb, var(--accent) ${String(strength)}%, transparent)`,
                }}
                onClick={() => {
                  if (annotation !== undefined) {
                    actions.openCommit(annotation.commitId);
                  }
                }}
                onContextMenu={(event) => {
                  onContextMenu(event, line);
                }}
              >
                {annotation?.groupStart === true && commit !== undefined && (
                  <>
                    {columns.author && (
                      <span className="truncate" style={{ width: `${String(authorWidth)}ch` }}>
                        {commit.authorName}
                      </span>
                    )}
                    {columns.date && (
                      <span className="shrink-0 text-muted" style={{ width: `${String(dateWidth)}ch` }}>
                        {commit.authorDate.slice(0, 10)}
                      </span>
                    )}
                    {columns.commit && (
                      <span className="shrink-0 text-muted" style={{ width: `${String(commitWidth)}ch` }}>
                        {commit.id.slice(0, 7)}
                      </span>
                    )}
                  </>
                )}
              </div>
            );
          })}
      </div>
      <div
        ref={ref}
        data-testid="annotate-text"
        aria-label={`Annotated content of ${path}`}
        className="min-h-0 flex-1"
      />
    </div>
  );
}
