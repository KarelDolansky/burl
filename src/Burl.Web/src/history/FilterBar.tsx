import { useQuery } from '@tanstack/react-query';
import { useEffect, useMemo, useState } from 'react';
import { fetchAuthors } from '../api/history';
import { queryKeys } from '../api/queryKeys';
import { useRefs } from '../app/useRefs';
import { Dropdown } from '../ui/Dropdown';
import { datePresets, filterChips, isoDate } from './filterChips';
import type { HistoryFilters } from './historyUrl';

/** Options listed in a dropdown at most; typing narrows them. */
const listedOptions = 100;

/** Milliseconds without typing before the text search runs. */
const typingPause = 300;

function toggle(values: readonly string[], value: string): string[] {
  return values.includes(value) ? values.filter((item) => item !== value) : [...values, value];
}

function CheckRow({
  checked,
  label,
  detail,
  onToggle,
}: {
  checked: boolean;
  label: string;
  detail?: string | undefined;
  onToggle: () => void;
}) {
  return (
    <label className="flex h-row cursor-default items-center gap-2 rounded-ui px-1 hover:bg-hover">
      <input type="checkbox" checked={checked} onChange={onToggle} />
      <span className="min-w-0 flex-1 truncate" title={label}>
        {label}
      </span>
      {detail !== undefined && <span className="shrink-0 font-mono text-small text-muted">{detail}</span>}
    </label>
  );
}

function BranchFilter({ repoId, filters, onChange }: FilterProps) {
  const [text, setText] = useState('');
  const refs = useRefs(repoId);
  const needle = text.trim().toLowerCase();
  const matches = (refs.data ?? [])
    .filter((ref) => ref.name.toLowerCase().includes(needle))
    .slice(0, listedOptions);
  const add = () => {
    const expression = text.trim();
    if (expression !== '' && !filters.refs.includes(expression)) {
      onChange({ ...filters, refs: [...filters.refs, expression] });
    }
    setText('');
  };
  return (
    <div className="flex flex-col gap-1">
      <input
        aria-label="Branch, tag or revision range"
        placeholder="Branch, tag, a..b or ^rev"
        className="h-6 rounded-ui border border-border bg-bg px-1"
        value={text}
        onChange={(event) => {
          setText(event.target.value);
        }}
        onKeyDown={(event) => {
          if (event.key === 'Enter') {
            event.preventDefault();
            add();
          }
        }}
      />
      {text.trim() !== '' && (
        <button type="button" className="h-row rounded-ui px-1 text-left hover:bg-hover" onClick={add}>
          Use <span className="font-mono">{text.trim()}</span>
        </button>
      )}
      <div className="max-h-64 overflow-y-auto">
        {matches.map((ref) => (
          <CheckRow
            key={ref.fullName}
            label={ref.name}
            detail={ref.kind === 'Tag' ? 'tag' : ref.kind === 'RemoteBranch' ? 'remote' : undefined}
            checked={filters.refs.includes(ref.fullName)}
            onToggle={() => {
              onChange({ ...filters, refs: toggle(filters.refs, ref.fullName) });
            }}
          />
        ))}
      </div>
      <button
        type="button"
        disabled={filters.refs.length === 0}
        className="h-6 rounded-ui border border-border bg-bg hover:bg-hover disabled:text-muted"
        onClick={() => {
          onChange({ ...filters, refs: [] });
        }}
      >
        All branches and tags
      </button>
    </div>
  );
}

/**
 * The authors of all commits. Git reads the whole history for them, so they load only while something shows them and
 * again only after a change of the repository.
 */
function useAuthors(repoId: string, enabled: boolean) {
  return useQuery({
    queryKey: queryKeys.authors(repoId),
    queryFn: ({ signal }) => fetchAuthors(repoId, signal),
    enabled,
    staleTime: Number.POSITIVE_INFINITY,
  });
}

function UserFilter({ repoId, filters, onChange }: FilterProps) {
  const [text, setText] = useState('');
  const authors = useAuthors(repoId, true);
  const needle = text.trim().toLowerCase();
  const me = authors.data?.me ?? null;
  const matches = (authors.data?.all ?? [])
    .filter((author) => `${author.name} ${author.email}`.toLowerCase().includes(needle))
    .slice(0, listedOptions);
  return (
    <div className="flex flex-col gap-1">
      <input
        aria-label="Find an author"
        placeholder="Name or e-mail"
        className="h-6 rounded-ui border border-border bg-bg px-1"
        value={text}
        onChange={(event) => {
          setText(event.target.value);
        }}
      />
      <div className="max-h-64 overflow-y-auto">
        {authors.isPending && <p className="px-1 text-muted">Loading…</p>}
        {me !== null && (
          <CheckRow
            label={`Me (${me})`}
            checked={filters.authors.includes(me)}
            onToggle={() => {
              onChange({ ...filters, authors: toggle(filters.authors, me) });
            }}
          />
        )}
        {matches.map((author) => (
          <CheckRow
            key={author.id}
            label={`${author.name} <${author.email}>`}
            detail={String(author.commits)}
            checked={filters.authors.includes(author.id)}
            onToggle={() => {
              onChange({ ...filters, authors: toggle(filters.authors, author.id) });
            }}
          />
        ))}
      </div>
    </div>
  );
}

function DateFilter({ filters, onChange, close }: FilterProps & { close: () => void }) {
  const today = new Date();
  return (
    <div className="flex flex-col gap-1">
      {datePresets.map((preset) => (
        <button
          key={preset.label}
          type="button"
          className="h-row rounded-ui px-1 text-left hover:bg-hover"
          onClick={() => {
            onChange({ ...filters, since: isoDate(preset.since(today)), until: null });
            close();
          }}
        >
          {preset.label}
        </button>
      ))}
      <label className="flex items-center gap-2">
        <span className="w-10 text-muted">From</span>
        <input
          type="date"
          className="h-6 flex-1 rounded-ui border border-border bg-bg px-1"
          value={filters.since ?? ''}
          onChange={(event) => {
            onChange({ ...filters, since: event.target.value === '' ? null : event.target.value });
          }}
        />
      </label>
      <label className="flex items-center gap-2">
        <span className="w-10 text-muted">To</span>
        <input
          type="date"
          className="h-6 flex-1 rounded-ui border border-border bg-bg px-1"
          value={filters.until ?? ''}
          onChange={(event) => {
            onChange({ ...filters, until: event.target.value === '' ? null : event.target.value });
          }}
        />
      </label>
    </div>
  );
}

function PathFilter({ filters, onChange }: FilterProps) {
  const [text, setText] = useState('');
  const add = () => {
    const path = text
      .trim()
      .replace(/^\.\/+/, '')
      .replace(/\/+$/, '');
    if (path !== '' && !filters.paths.includes(path)) {
      onChange({ ...filters, paths: [...filters.paths, path] });
    }
    setText('');
  };
  return (
    <div className="flex flex-col gap-1">
      <div className="flex gap-1">
        <input
          aria-label="Folder or file"
          placeholder="src/app.ts or docs"
          className="h-6 min-w-0 flex-1 rounded-ui border border-border bg-bg px-1 font-mono"
          value={text}
          onChange={(event) => {
            setText(event.target.value);
          }}
          onKeyDown={(event) => {
            if (event.key === 'Enter') {
              event.preventDefault();
              add();
            }
          }}
        />
        <button
          type="button"
          className="h-6 rounded-ui border border-border bg-bg px-2 hover:bg-hover"
          onClick={add}
        >
          Add
        </button>
      </div>
      <p className="text-small text-muted">Paths are relative to the repository root.</p>
    </div>
  );
}

function TextFilter({ filters, onChange }: Omit<FilterProps, 'repoId'>) {
  const [text, setText] = useState(filters.text);
  const [seen, setSeen] = useState(filters.text);

  // A change from outside (a removed chip, a URL) replaces what was typed.
  if (filters.text !== seen) {
    setSeen(filters.text);
    setText(filters.text);
  }
  // Typing changes the filter once it pauses, unless the address has changed meanwhile and this page is about to follow.
  useEffect(() => {
    if (text === filters.text) {
      return;
    }
    const address = window.location.href;
    const timer = setTimeout(() => {
      if (window.location.href === address) {
        onChange({ ...filters, text });
      }
    }, typingPause);
    return () => {
      clearTimeout(timer);
    };
  }, [text, filters, onChange]);

  const optionClass = (on: boolean) =>
    `h-6 w-7 rounded-ui border font-mono text-small ${on ? 'border-accent bg-select text-text' : 'border-border text-muted hover:bg-hover'}`;
  return (
    <div className="flex min-w-48 flex-1 items-center gap-1">
      <input
        type="search"
        aria-label="Search messages, ids and authors"
        placeholder="Search messages, ids, authors"
        className="h-6 min-w-0 flex-1 rounded-ui border border-border bg-bg px-1"
        value={text}
        onChange={(event) => {
          setText(event.target.value);
        }}
      />
      <button
        type="button"
        aria-pressed={filters.regex}
        title="Regular expression"
        className={optionClass(filters.regex)}
        onClick={() => {
          onChange({ ...filters, regex: !filters.regex });
        }}
      >
        .*
      </button>
      <button
        type="button"
        aria-pressed={filters.matchCase}
        title="Match case"
        className={optionClass(filters.matchCase)}
        onClick={() => {
          onChange({ ...filters, matchCase: !filters.matchCase });
        }}
      >
        Aa
      </button>
    </div>
  );
}

interface FilterProps {
  repoId: string;
  filters: HistoryFilters;
  onChange: (filters: HistoryFilters) => void;
}

/**
 * Filter bar of the History view (section 5): Branch, User (with "me"), Date, Paths and text search with regex and
 * match-case toggles; the active filters below as removable chips.
 */
export function FilterBar({ repoId, filters, onChange }: FilterProps) {
  const authors = useAuthors(repoId, filters.authors.length > 0);
  const chips = useMemo(() => filterChips(filters, authors.data?.me ?? null), [filters, authors.data]);
  return (
    <div className="flex shrink-0 flex-col gap-1 border-b border-border bg-panel-2 px-pad py-1 text-small">
      <div role="toolbar" aria-label="Filters" className="flex flex-wrap items-center gap-1">
        <Dropdown label="Branch" active={filters.refs.length > 0}>
          {() => <BranchFilter repoId={repoId} filters={filters} onChange={onChange} />}
        </Dropdown>
        <Dropdown label="User" active={filters.authors.length > 0}>
          {() => <UserFilter repoId={repoId} filters={filters} onChange={onChange} />}
        </Dropdown>
        <Dropdown label="Date" active={filters.since !== null || filters.until !== null}>
          {(close) => <DateFilter repoId={repoId} filters={filters} onChange={onChange} close={close} />}
        </Dropdown>
        <Dropdown label="Paths" active={filters.paths.length > 0}>
          {() => <PathFilter repoId={repoId} filters={filters} onChange={onChange} />}
        </Dropdown>
        <TextFilter filters={filters} onChange={onChange} />
      </div>
      {chips.length > 0 && (
        <div className="flex items-start gap-1">
          <ul
            aria-label="Active filters"
            className="flex max-h-24 min-w-0 flex-wrap items-center gap-1 overflow-y-auto"
          >
            {chips.map((chip) => (
              <li
                key={chip.key}
                className="flex h-5 max-w-80 items-center gap-1 rounded-full border border-border bg-panel pr-0.5 pl-2"
              >
                <span className="truncate" title={chip.label}>
                  {chip.label}
                </span>
                <button
                  type="button"
                  aria-label={`Remove ${chip.label}`}
                  className="flex size-4 items-center justify-center rounded-full text-muted hover:bg-hover hover:text-text"
                  onClick={() => {
                    onChange(chip.remove(filters));
                  }}
                >
                  ×
                </button>
              </li>
            ))}
          </ul>
          {chips.length > 1 && (
            <button
              type="button"
              className="h-5 shrink-0 rounded-ui px-1 text-accent hover:underline"
              onClick={() => {
                onChange({
                  refs: [],
                  paths: [],
                  authors: [],
                  since: null,
                  until: null,
                  text: '',
                  regex: false,
                  matchCase: false,
                });
              }}
            >
              Clear all
            </button>
          )}
        </div>
      )}
    </div>
  );
}
