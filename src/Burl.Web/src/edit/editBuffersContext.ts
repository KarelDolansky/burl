import { createContext } from 'react';
import type { EditBuffers } from './editBuffers';

export const EditBuffersContext = createContext<EditBuffers | null>(null);
