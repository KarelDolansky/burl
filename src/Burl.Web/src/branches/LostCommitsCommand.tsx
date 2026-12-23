import { useState } from 'react';
import { useNavigate } from 'react-router';
import { useCommand } from '../keyboard/useCommand';
import { DismissibleError } from '../ui/DismissibleError';
import { LostCommitsDialog } from './LostCommitsDialog';
import { useBranchActions } from './useBranchActions';

const nothing = () => undefined;

/** "Recover lost commits…" of a repository tab, in any view: a branch at one of them, or its history. */
export function LostCommitsCommand({
  repoId,
  writable,
  hasWorkingTree,
}: {
  repoId: string;
  writable: boolean;
  hasWorkingTree: boolean;
}) {
  const navigate = useNavigate();
  const [open, setOpen] = useState(false);
  const actions = useBranchActions(repoId, hasWorkingTree, nothing, 'lost-commits');
  const { writes } = actions;
  useCommand('branch.recover', () => {
    setOpen(true);
  });

  return (
    <>
      {writes.failure !== null && (
        <DismissibleError error={writes.failure} onDismiss={writes.dismissFailure} />
      )}
      {open && (
        <LostCommitsDialog
          repoId={repoId}
          onCreateBranch={
            writable
              ? (commit) => {
                  setOpen(false);
                  actions.create(commit.id, `${commit.id.slice(0, 7)} ${commit.subject}`);
                }
              : undefined
          }
          onShowHistory={(commit) => {
            setOpen(false);
            const search = new URLSearchParams({ ref: commit.id, commit: commit.id });
            void navigate(`/repo/${repoId}/history?${search.toString()}`);
          }}
          onClose={() => {
            setOpen(false);
          }}
        />
      )}
      {actions.dialogs}
    </>
  );
}
