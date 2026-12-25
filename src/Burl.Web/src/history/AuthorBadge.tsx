import { authorLane, initials } from './author';
import { laneColour } from './graphGeometry';

/** The author's initials in the colour of their e-mail (of the name without one), next to the name that says who it is. */
export function AuthorBadge({ name, email }: { name: string; email: string }) {
  const colour = laneColour(authorLane(email === '' ? name : email));
  return (
    <span
      aria-hidden="true"
      className="inline-flex size-[1.45em] shrink-0 items-center justify-center rounded-full border text-text"
      style={{ borderColor: colour, background: `color-mix(in srgb, ${colour} 22%, transparent)` }}
    >
      <span className="text-[0.7em] leading-none font-semibold">{initials(name)}</span>
    </span>
  );
}
