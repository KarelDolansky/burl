/** Pane header (docs/design.md): title in weight 600, a muted count or path, then controls on the right. */
export function PaneHeader({
  title,
  detail,
  children,
}: {
  title: string;
  detail?: string | undefined;
  children?: React.ReactNode;
}) {
  return (
    <div className="flex h-pane-head shrink-0 items-center gap-2 border-b border-border bg-panel-2 px-pad text-small">
      <span className="font-semibold">{title}</span>
      {detail !== undefined && <span className="truncate text-muted">{detail}</span>}
      <span className="flex-1" />
      {children}
    </div>
  );
}
