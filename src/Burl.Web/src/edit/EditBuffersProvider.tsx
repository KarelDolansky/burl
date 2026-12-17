import { useState, type ReactNode } from 'react';
import { EditBuffers } from './editBuffers';
import { EditBuffersContext } from './editBuffersContext';

/** Holds the edit buffers of the window. */
export function EditBuffersProvider({ children, store }: { children: ReactNode; store?: EditBuffers }) {
  const [created] = useState(() => store ?? new EditBuffers());
  return <EditBuffersContext value={created}>{children}</EditBuffersContext>;
}
