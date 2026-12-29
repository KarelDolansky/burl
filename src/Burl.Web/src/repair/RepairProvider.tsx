import { useCallback, useState, type ReactNode } from 'react';
import { useCommand } from '../keyboard/useCommand';
import { RepairContext } from './repairContext';
import { RepairDialog } from './RepairDialog';

/** Offers the repair of a repository to the errors in its tab and as a command. */
export function RepairProvider({
  repoId,
  available,
  children,
}: {
  repoId: string;
  /** False in a repository Burl only reads. */
  available: boolean;
  children: ReactNode;
}) {
  const [open, setOpen] = useState(false);
  const show = useCallback(() => {
    setOpen(true);
  }, []);
  useCommand('repository.repair', show, available);

  return (
    <RepairContext value={available ? show : null}>
      {children}
      {open && (
        <RepairDialog
          repoId={repoId}
          onClose={() => {
            setOpen(false);
          }}
        />
      )}
    </RepairContext>
  );
}
