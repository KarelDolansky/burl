import { useContext, useState } from 'react';
import type { ApiError } from '../api/problem';
import { OpenAfterHeadRepair } from './OpenAfterHeadRepair';
import { RepairContext } from './repairContext';

const repairable = new Set(['head-damaged', 'index-damaged', 'objects-damaged', 'contents-damaged']);

/** Whether a repair may help. git having the branch under another name is no damage. */
function isDamage(error: ApiError): boolean {
  return (
    error.problem?.isDamaged === true ||
    (error.kind !== undefined && repairable.has(error.kind)) ||
    (error.kind === 'head-unreadable' && typeof error.problem?.stored !== 'string')
  );
}

/** "Repair…" for an error about a damaged repository: in its tab, or before it opens when its HEAD is damaged. */
export function RepairAction({ error }: { error: ApiError }) {
  const repair = useContext(RepairContext);
  const [choosing, setChoosing] = useState(false);
  const { choices, repositoryPath } = error.problem ?? {};
  const canOpen = repair === null && choices !== undefined && repositoryPath !== undefined;
  if (!canOpen && (repair === null || !isDamage(error))) {
    return null;
  }

  return (
    <>
      <button
        type="button"
        className="mt-1 self-start rounded-ui border border-border bg-panel px-2 text-small hover:bg-hover"
        onClick={
          repair ??
          (() => {
            setChoosing(true);
          })
        }
      >
        Repair…
      </button>
      {canOpen && choosing && (
        <OpenAfterHeadRepair
          path={repositoryPath}
          choices={choices}
          failure={error}
          onClose={() => {
            setChoosing(false);
          }}
        />
      )}
    </>
  );
}
