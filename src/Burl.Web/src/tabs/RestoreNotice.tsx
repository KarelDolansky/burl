import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { forgetPreviousTabs, restorePreviousTabs } from '../api/appState';
import { queryKeys } from '../api/queryKeys';
import { OpenAfterHeadRepair } from '../repair/OpenAfterHeadRepair';
import { DismissibleError } from '../ui/DismissibleError';
import { useRestoreTabs } from './useRestoreTabs';
import { useIsRestoringTabs, useSkippedTabs, useTabSession } from './useTabSession';

const buttonClass = 'h-6 rounded-ui border border-border bg-panel-2 px-2 hover:bg-hover disabled:opacity-50';

/**
 * Lists the tabs of the last session that could not be opened again, until dismissed. Tabs on a server or a drive that
 * was not reached are kept for the next start; they can be tried again or closed.
 */
export function RestoreNotice() {
  const queryClient = useQueryClient();
  const session = useTabSession();
  const skipped = useSkippedTabs();
  const restoring = useIsRestoringTabs();
  const restoreTabs = useRestoreTabs();
  const retry = useMutation({ mutationFn: () => restoreTabs(restorePreviousTabs) });
  const close = useMutation({
    mutationFn: forgetPreviousTabs,
    onSuccess: async () => {
      session.setSkipped([]);
      await queryClient.invalidateQueries({ queryKey: queryKeys.previousTabs });
    },
  });
  const [repairing, setRepairing] = useState<string | null>(null);
  if (skipped.length === 0) {
    return null;
  }

  const unavailable = skipped.filter((tab) => tab.canRetry).length;
  const pending = restoring || close.isPending;
  const failed = retry.error !== null ? retry : close;
  const repaired = skipped.find((tab) => tab.path === repairing);
  return (
    <>
      <div
        role="status"
        className="flex items-start gap-2 border-b border-border bg-mod-bg px-pad py-1 text-small"
      >
        <div className="flex min-w-0 flex-1 flex-col gap-0.5">
          <p>
            {skipped.length === 1
              ? 'A tab from the last session could not be reopened:'
              : `${String(skipped.length)} tabs from the last session could not be reopened:`}
          </p>
          <ul className="flex flex-col">
            {skipped.map((tab) => (
              <li key={tab.path} className="wrap-anywhere">
                <span className="font-mono">{tab.path}</span>{' '}
                <span className="text-muted">({tab.reason})</span>
                {tab.damagedHead !== null && (
                  <button
                    type="button"
                    className={`ml-1 ${buttonClass}`}
                    disabled={pending}
                    onClick={() => {
                      setRepairing(tab.path);
                    }}
                  >
                    Repair…
                  </button>
                )}
              </li>
            ))}
          </ul>
        </div>
        {unavailable > 0 && (
          <>
            <button
              type="button"
              className={buttonClass}
              disabled={pending}
              onClick={() => {
                retry.mutate();
              }}
            >
              {restoring ? 'Connecting…' : 'Retry'}
            </button>
            <button
              type="button"
              className={buttonClass}
              disabled={pending}
              title="Do not open them at the next start either"
              onClick={() => {
                close.mutate();
              }}
            >
              {unavailable === 1 ? 'Close the tab' : 'Close the tabs'}
            </button>
          </>
        )}
        <button
          type="button"
          className={buttonClass}
          disabled={pending}
          title={
            unavailable > 0
              ? 'Hide this notice; tabs whose server or drive was not reached are tried again at the next start'
              : undefined
          }
          onClick={() => {
            session.setSkipped([]);
          }}
        >
          Dismiss
        </button>
      </div>
      {failed.error !== null && <DismissibleError error={failed.error} onDismiss={failed.reset} />}
      {repaired !== undefined && repaired.damagedHead !== null && (
        <OpenAfterHeadRepair
          path={repaired.path}
          choices={repaired.damagedHead}
          onClose={() => {
            setRepairing(null);
          }}
        />
      )}
    </>
  );
}
