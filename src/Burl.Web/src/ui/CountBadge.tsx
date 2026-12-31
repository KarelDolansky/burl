/** The number of items in a group, or of commits that a branch is ahead or behind. */
export function CountBadge({ children, title }: { children: React.ReactNode; title?: string }) {
  return (
    <span
      title={title}
      className="shrink-0 rounded-full bg-select px-1.5 text-small leading-[1.45] font-semibold tabular-nums"
    >
      {children}
    </span>
  );
}
