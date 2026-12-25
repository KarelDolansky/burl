/** Explains why Burl asks before a write that takes commits off the branch, although it does not know that they are pushed. */
export function UnreadableRemoteBranch({ name }: { name: string }) {
  return (
    <>
      <p>
        git cannot read <span className="font-mono">{name}</span>, so Burl cannot tell whether the commits are
        already there.
      </p>
      <p className="text-muted">
        If they are, others may have them, the two branches diverge, and only a forced push replaces the
        commits there.
      </p>
    </>
  );
}
