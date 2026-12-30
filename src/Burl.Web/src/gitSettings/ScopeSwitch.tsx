import { useId } from 'react';
import type { RepositoryInfo } from '../api/repositories';
import { repositoryTitle } from '../app/paths';
import { visibleText } from '../ui/visibleText';

function segmentClass(isShown: boolean): string {
  return `h-7 max-w-72 truncate px-2.5 ${isShown ? 'bg-select text-text' : 'bg-bg text-muted not-disabled:hover:bg-hover'}`;
}

/** Chooses between the settings for all repositories and those of one: of `candidate`, or of one from the list. */
export function ScopeSwitch({
  repositories,
  candidate,
  shown,
  disabled,
  onChange,
}: {
  repositories: readonly RepositoryInfo[];
  candidate: RepositoryInfo | undefined;
  /** The repository whose settings are shown; undefined for all. */
  shown: RepositoryInfo | undefined;
  disabled: boolean;
  onChange: (repository: RepositoryInfo | undefined) => void;
}) {
  const id = useId();
  return (
    <div
      role="group"
      aria-label="Whose settings"
      className="flex divide-x divide-border overflow-hidden rounded-ui border border-border"
    >
      <button
        type="button"
        aria-pressed={shown === undefined}
        className={segmentClass(shown === undefined)}
        disabled={disabled}
        onClick={() => {
          onChange(undefined);
        }}
      >
        All my repositories
      </button>
      {candidate !== undefined ? (
        <button
          type="button"
          aria-pressed={shown !== undefined}
          className={segmentClass(shown !== undefined)}
          disabled={disabled}
          onClick={() => {
            onChange(candidate);
          }}
        >
          This repository: {visibleText(repositoryTitle(candidate))}
        </button>
      ) : (
        repositories.length > 0 && (
          <>
            <label className="sr-only" htmlFor={id}>
              One repository
            </label>
            <select
              id={id}
              className={segmentClass(false)}
              disabled={disabled}
              value=""
              onChange={(event) => {
                onChange(repositories.find((repository) => repository.id === event.target.value));
              }}
            >
              <option value="" disabled>
                One repository…
              </option>
              {repositories.map((repository) => (
                <option key={repository.id} value={repository.id}>
                  {visibleText(repositoryTitle(repository))}
                </option>
              ))}
            </select>
          </>
        )
      )}
    </div>
  );
}
