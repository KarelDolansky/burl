import { configure } from '@testing-library/react';
import { FakeEventSource } from './fakeEventSource';

/** The default of one second is too short on a busy machine; a test that finds its element does not wait longer. */
configure({ asyncUtilTimeout: 5000 });

/**
 * jsdom has no layout: every element measures 0 × 0, so virtualised lists would render no rows. Tests give every
 * element a fixed viewport-sized box instead.
 */
const box = { width: 1024, height: 768 };

for (const [property, value] of [
  ['clientWidth', box.width],
  ['clientHeight', box.height],
  ['offsetWidth', box.width],
  ['offsetHeight', box.height],
] as const) {
  Object.defineProperty(HTMLElement.prototype, property, { configurable: true, get: () => value });
}

HTMLElement.prototype.getBoundingClientRect = () => DOMRect.fromRect(box);

/** jsdom does not scroll; elements are always in view. */
HTMLElement.prototype.scrollIntoView = () => undefined;

globalThis.EventSource = FakeEventSource as unknown as typeof EventSource;

// jsdom has no media queries; without one the operating system asks for nothing.
window.matchMedia = (media) =>
  Object.assign(new EventTarget(), {
    media,
    matches: false,
    onchange: null,
    addListener: () => undefined,
    removeListener: () => undefined,
  });

// jsdom has no streams, but the body of Node's Response is one.
globalThis.ReadableStream = new Response('').body?.constructor as typeof ReadableStream;
