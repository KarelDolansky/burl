import { afterEach, beforeEach, expect, it } from 'vitest';
import { guardDrops } from './dropGuard';

let end: () => void;

beforeEach(() => {
  end = guardDrops(window);
});

afterEach(() => {
  end();
});

/** Sends a drag event with these types from an element of the page (jsdom has no `DragEvent`). */
function send(name: 'dragover' | 'drop', types: string[]): { prevented: boolean; effect: string } {
  const dataTransfer = { types, dropEffect: 'copy' };
  const event = new Event(name, { bubbles: true, cancelable: true });
  Object.defineProperty(event, 'dataTransfer', { value: dataTransfer });
  document.body.dispatchEvent(event);
  return { prevented: event.defaultPrevented, effect: dataTransfer.dropEffect };
}

it.each([[['Files']], [['text/uri-list']], [['text/uri-list', 'text/html']]])(
  'refuses files and links: %j',
  (types) => {
    expect(send('dragover', types)).toEqual({ prevented: true, effect: 'none' });
    expect(send('drop', types)).toEqual({ prevented: true, effect: 'none' });
  },
);

it('leaves dragged text to the field it is dropped on', () => {
  expect(send('dragover', ['text/plain'])).toEqual({ prevented: false, effect: 'copy' });
  expect(send('drop', ['text/plain'])).toEqual({ prevented: false, effect: 'copy' });
});
