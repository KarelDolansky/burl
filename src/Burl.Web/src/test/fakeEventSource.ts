/** jsdom has no EventSource. Tests drive this stand-in: every instance is listed until closed. */
export class FakeEventSource extends EventTarget {
  static readonly open: FakeEventSource[] = [];

  readonly url: string;
  readyState = 0;

  constructor(url: string | URL) {
    super();
    this.url = String(url);
    FakeEventSource.open.push(this);
  }

  /** Dispatches a server-sent event of `type`. */
  emit(type: string, data = ''): void {
    this.dispatchEvent(new MessageEvent(type, { data }));
  }

  /** Reports a lost connection, as the browser does before it reconnects. */
  fail(): void {
    this.dispatchEvent(new Event('error'));
  }

  close(): void {
    this.readyState = 2;
    FakeEventSource.open.splice(FakeEventSource.open.indexOf(this), 1);
  }
}
