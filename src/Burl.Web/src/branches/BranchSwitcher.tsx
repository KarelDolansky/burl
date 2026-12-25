import { useQuery } from '@tanstack/react-query';
import { useEffect, useId, useMemo, useRef, useState, type KeyboardEvent } from 'react';
import { fetchRefs } from '../api/history';
import { queryKeys } from '../api/queryKeys';
import { relativeTime } from '../history/relativeTime';
import { useCommand } from '../keyboard/useCommand';
import { DismissibleError } from '../ui/DismissibleError';
import { ErrorMessage } from '../ui/ErrorMessage';
import { BranchIcon, PlusIcon } from '../ui/icons';
import { Modal } from '../ui/Modal';
import { useNow } from '../ui/useNow';
import { switchSections, type SwitchOption } from './switchOptions';
import { useBranchActions } from './useBranchActions';
import { visibleText } from '../ui/visibleText';

function OptionContent({ option, now }: { option: SwitchOption; now: Date }) {
  if (option.kind === 'create') {
    return (
      <>
        <PlusIcon />
        <span className="truncate">
          {option.name === '' ? (
            'New branch…'
          ) : (
            <>
              New branch <span className="font-semibold">{visibleText(option.name)}</span>…
            </>
          )}
        </span>
      </>
    );
  }
  const { ref } = option;
  return (
    <>
      <BranchIcon />
      <span className="max-w-[60%] shrink-0 truncate">{visibleText(ref.name)}</span>
      <span className="truncate text-small text-muted">{ref.tip.subject}</span>
      <span className="ml-auto shrink-0 text-small text-muted">
        {relativeTime(new Date(ref.tip.committedAt), now)}
      </span>
    </>
  );
}

/**
 * Picker of the branch to switch to. The text typed in finds local branches and remote branches without a local one,
 * and names a new branch. Enter chooses, Escape closes.
 */
function BranchPicker({
  repoId,
  canCreate,
  onChoose,
  onClose,
}: {
  repoId: string;
  /** There is a commit a new branch can start at. */
  canCreate: boolean;
  onChoose: (option: SwitchOption) => void;
  onClose: () => void;
}) {
  const id = useId();
  const input = useRef<HTMLInputElement>(null);
  const [filter, setFilter] = useState('');
  const [active, setActive] = useState(0);
  const refs = useQuery({ queryKey: queryKeys.refs(repoId), queryFn: () => fetchRefs(repoId) });
  const now = useNow();
  const sections = useMemo(
    () =>
      refs.data === undefined
        ? []
        : switchSections(refs.data, filter).filter(
            (section) => canCreate || section.options.every((option) => option.kind !== 'create'),
          ),
    [refs.data, filter, canCreate],
  );
  const options = useMemo(() => sections.flatMap((section) => section.options), [sections]);
  const current = Math.min(active, options.length - 1);

  useEffect(() => {
    input.current?.focus();
  }, []);

  useEffect(() => {
    document.getElementById(`${id}-option-${String(current)}`)?.scrollIntoView({ block: 'nearest' });
  }, [id, current]);

  const onKeyDown = (event: KeyboardEvent) => {
    const targets: Record<string, number> = {
      ArrowDown: current + 1,
      ArrowUp: current - 1,
      PageDown: current + 10,
      PageUp: current - 10,
    };
    const target = targets[event.key];
    const chosen = options[current];
    if (target !== undefined) {
      event.preventDefault();
      setActive(Math.max(0, Math.min(target, options.length - 1)));
    } else if (event.key === 'Enter' && chosen !== undefined) {
      event.preventDefault();
      onChoose(chosen);
    }
  };

  let index = 0;
  return (
    <Modal
      layout="picker"
      width="w-[560px]"
      label="Switch to a branch"
      onDismiss={onClose}
      onKeyDown={onKeyDown}
    >
      <div className="border-b border-border p-pad">
        <input
          ref={input}
          role="combobox"
          aria-expanded="true"
          aria-controls={`${id}-list`}
          aria-activedescendant={options.length === 0 ? undefined : `${id}-option-${String(current)}`}
          aria-label="Branch"
          placeholder="Switch to a branch, or name a new one"
          className="w-full rounded-ui border border-border bg-bg px-2 py-1 outline-none focus-visible:border-focus"
          value={filter}
          onChange={(event) => {
            setFilter(event.target.value);
            setActive(0);
          }}
        />
      </div>
      {refs.error !== null && (
        <div className="border-b border-border p-pad">
          <ErrorMessage error={refs.error} />
        </div>
      )}
      <div
        id={`${id}-list`}
        role="listbox"
        aria-label="Branches"
        className="min-h-0 flex-1 overflow-y-auto py-1"
      >
        {refs.isPending && <p className="px-pad py-1 text-muted">Loading…</p>}
        {refs.isSuccess && options.length === 0 && <p className="px-pad py-1 text-muted">Nothing matches.</p>}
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
                  key={option.kind === 'create' ? 'create' : option.ref.fullName}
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
                    onChoose(option);
                  }}
                >
                  <OptionContent option={option} now={now} />
                </div>
              );
            })}
            {section.hidden > 0 && (
              <p className="px-pad text-small text-muted">{section.hidden} more. Type to narrow the list.</p>
            )}
          </div>
        ))}
      </div>
    </Modal>
  );
}

const nothing = () => undefined;

/**
 * The branch switcher of a repository tab, opened by the branch in the status strip or its command: its picker, the
 * dialogs of what was chosen, and git's refusal.
 */
export function BranchSwitcher({
  repoId,
  headCommit,
  open,
  onOpen,
  onClose,
}: {
  repoId: string;
  /** The commit a new branch starts at; null before the first commit. */
  headCommit: string | null;
  open: boolean;
  onOpen: () => void;
  onClose: () => void;
}) {
  const actions = useBranchActions(repoId, true, nothing, 'branch-switcher');
  useCommand('branch.switch', onOpen, !actions.writes.pending);

  const choose = (option: SwitchOption) => {
    onClose();
    switch (option.kind) {
      case 'branch':
        actions.switchTo(option.ref.name);
        return;
      case 'remote':
        actions.checkOutRemote(option.ref.fullName, option.name);
        return;
      case 'create':
        if (headCommit !== null) {
          actions.create(headCommit, 'the current commit', option.name);
        }
        return;
    }
  };

  return (
    <>
      {open && (
        <BranchPicker repoId={repoId} canCreate={headCommit !== null} onChoose={choose} onClose={onClose} />
      )}
      {actions.dialogs}
      {actions.writes.failure !== null && (
        <DismissibleError error={actions.writes.failure} onDismiss={actions.writes.dismissFailure} />
      )}
    </>
  );
}
