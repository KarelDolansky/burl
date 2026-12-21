import { useState } from 'react';
import { useNavigate } from 'react-router';
import { RevisionPicker } from '../changes/RevisionPicker';
import { useCommand } from '../keyboard/useCommand';
import { writeFilters, readFilters } from './historyUrl';

/**
 * "Go to a branch, tag or commit" of a repository tab: picks a revision and shows the History view from it, with
 * the commit selected, as `burl show` does.
 */
export function GoToRevision({ repoId }: { repoId: string }) {
  const navigate = useNavigate();
  const [picking, setPicking] = useState(false);
  useCommand('history.goTo', () => {
    setPicking(true);
  });
  if (!picking) {
    return null;
  }
  return (
    <RevisionPicker
      repoId={repoId}
      path={null}
      title="Go to a branch, tag or commit"
      onChoose={(choice) => {
        setPicking(false);
        const search = writeFilters(new URLSearchParams(), {
          ...readFilters(new URLSearchParams()),
          refs: [choice.revision],
        });
        search.set('commit', choice.commit);
        void navigate(`/repo/${repoId}/history?${search.toString()}`);
      }}
      onClose={() => {
        setPicking(false);
      }}
    />
  );
}
