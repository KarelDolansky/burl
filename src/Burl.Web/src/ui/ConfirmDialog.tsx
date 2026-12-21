import type { ReactNode } from 'react';
import { ChoiceDialog } from './ChoiceDialog';

/**
 * Asks before an action. Cancel has the focus, so Enter alone changes nothing; Escape cancels. A destructive action's
 * button is drawn in the deletion colour.
 */
export function ConfirmDialog({
  title,
  children,
  confirmLabel,
  destructive = false,
  onConfirm,
  onCancel,
}: {
  title: string;
  children: ReactNode;
  confirmLabel: string;
  destructive?: boolean;
  onConfirm: () => void;
  onCancel: () => void;
}) {
  return (
    <ChoiceDialog
      title={title}
      choices={[{ label: confirmLabel, onSelect: onConfirm, destructive }]}
      onCancel={onCancel}
    >
      {children}
    </ChoiceDialog>
  );
}
