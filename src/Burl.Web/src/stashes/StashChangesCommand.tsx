import { useCommand } from '../keyboard/useCommand';
import { StashNotices } from './StashNotices';
import { useStashActions } from './useStashActions';

/** "Stash the changes…" of a repository tab, from the command palette in any view. */
export function StashChangesCommand({ repoId, hasWorkingTree }: { repoId: string; hasWorkingTree: boolean }) {
  const actions = useStashActions(repoId, 'stash-command');
  useCommand('stash.push', actions.stashChanges, hasWorkingTree && !actions.pending);
  return (
    <>
      <StashNotices actions={actions} />
      {actions.dialogs}
    </>
  );
}
