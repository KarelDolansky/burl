import { useState } from 'react';
import type { TrustInfo } from '../api/repositories';
import { ErrorMessage } from '../ui/ErrorMessage';
import { useTrustRepository } from './useTrustRepository';

const dismissedKey = (repoId: string) => `burl.trust-prompt-dismissed.${repoId}`;

/** Whether the user chose "Keep restricted" for the repository in this window session. */
function useDismissal(repoId: string): [boolean, (dismissed: boolean) => void] {
  const [dismissed, setDismissed] = useState(() => sessionStorage.getItem(dismissedKey(repoId)) !== null);
  return [
    dismissed,
    (value) => {
      if (value) {
        sessionStorage.setItem(dismissedKey(repoId), '1');
      } else {
        sessionStorage.removeItem(dismissedKey(repoId));
      }
      setDismissed(value);
    },
  ];
}

const buttonClass = 'rounded-ui border border-border px-2 text-small hover:bg-hover disabled:opacity-60';

/**
 * Trust prompt for a repository whose own config defines commands git would run (4.6). Until the user trusts it,
 * the repository is open in restricted mode and a banner says so.
 */
export function TrustNotice({ repoId, trust }: { repoId: string; trust: TrustInfo }) {
  const [dismissed, setDismissed] = useDismissal(repoId);
  const trustRepository = useTrustRepository(repoId);

  if (!trust.isRestricted) {
    return null;
  }

  if (dismissed) {
    return (
      <div
        role="status"
        className="flex shrink-0 items-center gap-2 border-b border-border bg-mod-bg px-pad py-0.5 text-small"
      >
        <p className="flex-1">
          Restricted mode: commands defined in this repository&apos;s configuration do not run.
        </p>
        <button
          type="button"
          className={buttonClass}
          onClick={() => {
            setDismissed(false);
          }}
        >
          Review…
        </button>
      </div>
    );
  }

  return (
    <section
      aria-label="Trust this repository?"
      className="flex shrink-0 flex-col gap-2 border-b border-border bg-mod-bg px-pad py-2 text-small"
    >
      <p className="font-semibold">
        This repository&apos;s configuration defines commands that git would run. Trust this repository?
      </p>
      <ul className="flex flex-col gap-1">
        {trust.commandSettings.map((setting) => (
          <li key={`${setting.origin}\n${setting.key}`} className="flex flex-col">
            <code className="font-mono break-all">
              {setting.key} = {setting.value}
            </code>
            <span className="text-muted">{setting.origin}</span>
          </li>
        ))}
      </ul>
      <p className="text-muted">
        Until you trust it, the repository is open in restricted mode and these commands do not run. Trust
        only repositories whose configuration you know.
      </p>
      {trustRepository.error !== null && <ErrorMessage error={trustRepository.error} />}
      <div className="flex gap-2">
        <button
          type="button"
          className="rounded-ui bg-accent px-2 text-small text-accent-text disabled:opacity-60"
          disabled={trustRepository.isPending}
          onClick={() => {
            trustRepository.mutate();
          }}
        >
          Trust repository
        </button>
        <button
          type="button"
          className={buttonClass}
          disabled={trustRepository.isPending}
          onClick={() => {
            setDismissed(true);
          }}
        >
          Keep restricted
        </button>
      </div>
    </section>
  );
}
