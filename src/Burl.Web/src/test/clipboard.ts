import { vi } from 'vitest';

/** Gives `navigator` a clipboard (jsdom has none) whose `writeText` is a spy. */
export function stubClipboard(writeText: (text: string) => Promise<void> = () => Promise.resolve()) {
  const spy = vi.fn(writeText);
  Object.defineProperty(navigator, 'clipboard', { value: { writeText: spy }, configurable: true });
  return { writeText: spy };
}

/** Takes the stubbed clipboard away again. */
export function removeClipboard(): void {
  Reflect.deleteProperty(navigator, 'clipboard');
}
