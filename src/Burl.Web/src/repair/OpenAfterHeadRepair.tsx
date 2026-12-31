import type { HeadChoices } from '../api/repair';
import { useOpenRepository } from '../app/useOpenRepository';
import { useRepositoryStates } from '../app/useRepositoryState';
import { useTabSession } from '../tabs/useTabSession';
import { HeadRepairDialog } from './HeadRepairDialog';
import { lastRepairState, type LastRepair } from './lastRepair';

/** Repairs the HEAD of a repository that git cannot open, then opens it and takes back that it did not open. */
export function OpenAfterHeadRepair({
  path,
  choices,
  failure,
  onClose,
}: {
  path: string;
  choices: HeadChoices;
  /** The error that led here, which the tab session may show. */
  failure?: Error;
  onClose: () => void;
}) {
  const open = useOpenRepository();
  const states = useRepositoryStates();
  const session = useTabSession();

  return (
    <HeadRepairDialog
      path={path}
      choices={choices}
      onRepaired={async (id, target) => {
        const repository = await open.mutateAsync({ path });
        if (!choices.isInTables) {
          states.of(repository.id).set(lastRepairState, { id, file: 'HEAD', target } satisfies LastRepair);
        }
        if (failure !== undefined) {
          session.dismissOpenFailure(failure);
        }
        session.setSkipped(session.skipped().filter((tab) => tab.path !== path));
        onClose();
      }}
      onClose={onClose}
    />
  );
}
