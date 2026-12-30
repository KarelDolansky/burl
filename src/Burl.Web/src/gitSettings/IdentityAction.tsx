import { useEffect, useRef, useState } from 'react';
import { useParams } from 'react-router';
import { IdentityDialog } from './IdentityDialog';

/** "Set name and e-mail…" for an error of a repository tab that says that git does not know them. */
export function IdentityAction() {
  const { repoId } = useParams();
  const [state, setState] = useState<'asking' | 'saved' | null>(null);
  const result = useRef<HTMLParagraphElement>(null);

  useEffect(() => {
    if (state === 'saved') {
      result.current?.focus();
    }
  }, [state]);

  if (repoId === undefined) {
    return null;
  }
  if (state === 'saved') {
    return (
      <p ref={result} role="status" tabIndex={-1} className="outline-none">
        Your name and e-mail are set now. Try it again.
      </p>
    );
  }

  return (
    <>
      <button
        type="button"
        className="mt-1 self-start rounded-ui border border-border bg-panel px-2 text-small hover:bg-hover"
        onClick={() => {
          setState('asking');
        }}
      >
        Set name and e-mail…
      </button>
      {state === 'asking' && (
        <IdentityDialog
          repoId={repoId}
          onSaved={() => {
            setState('saved');
          }}
          onClose={() => {
            setState(null);
          }}
        />
      )}
    </>
  );
}
