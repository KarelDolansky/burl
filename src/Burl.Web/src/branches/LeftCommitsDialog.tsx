import { ChoiceDialog } from '../ui/ChoiceDialog';
import type { LeftCommits } from './useBranchWrites';

/** Asks before a switch away from commits that no branch or tag has, for example those made on a checked-out tag. */
export function LeftCommitsDialog({
  left,
  keepsReflog,
  onKeep,
  onLeave,
  onCancel,
}: {
  left: LeftCommits;
  keepsReflog: boolean;
  onKeep: () => void;
  onLeave: () => void;
  onCancel: () => void;
}) {
  const them = left.count === 1 ? 'it' : 'them';
  const commits =
    left.count === null ? 'commits' : left.count === 1 ? 'a commit' : `${String(left.count)} commits`;
  const earlier = (left.count ?? 1) - 1;
  return (
    <ChoiceDialog
      title={`Leave ${commits} behind?`}
      choices={[
        { label: `Keep ${them} on a branch…`, onSelect: onKeep },
        { label: `Leave ${them}`, onSelect: onLeave, destructive: true },
      ]}
      onCancel={onCancel}
    >
      <p>
        <span className="font-mono">{left.commit.slice(0, 7)}</span>
        {left.count === null
          ? ' may be on no branch or tag. Git could not tell.'
          : earlier === 0
            ? ' is on no branch or tag.'
            : ` and ${earlier === 1 ? 'the commit' : `${String(earlier)} commits`} before it are on no branch or tag.`}
      </p>
      <p className="text-muted">
        {keepsReflog
          ? `After the switch only “Lost commits…” in the Branches view finds ${them}, for a limited time.`
          : `This repository keeps no reflog, so nothing finds ${them} after the switch.`}
      </p>
    </ChoiceDialog>
  );
}
