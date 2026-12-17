/**
 * Reads a JSON array while it arrives: each {@link push} of text returns the elements completed so far. Elements are
 * found by tracking nesting outside strings, then parsed with `JSON.parse`.
 */
export class JsonArrayReader {
  private buffer = '';
  private scanned = 0;
  private depth = 0;
  private inString = false;
  private escaped = false;
  private elementStart = -1;
  private closed = false;

  push(text: string): unknown[] {
    this.buffer += text;
    const elements: unknown[] = [];
    let consumed = 0;
    for (let index = this.scanned; index < this.buffer.length; index++) {
      const char = this.buffer[index];
      if (this.inString) {
        if (this.escaped) {
          this.escaped = false;
        } else if (char === '\\') {
          this.escaped = true;
        } else if (char === '"') {
          this.inString = false;
        }
        continue;
      }
      if (char === '"') {
        this.inString = true;
        this.startElement(index);
      } else if (char === '[' || char === '{') {
        if (this.depth === 0) {
          if (char !== '[' || this.closed) {
            throw new SyntaxError(`Expected one JSON array, found '${char}'.`);
          }
        } else {
          this.startElement(index);
        }
        this.depth += 1;
      } else if (char === ']' || char === '}') {
        this.depth -= 1;
        if (this.depth === 0) {
          this.finishElement(index, elements);
          this.closed = true;
          consumed = index + 1;
        } else if (this.depth === 1 && this.elementStart >= 0) {
          elements.push(JSON.parse(this.buffer.slice(this.elementStart, index + 1)));
          this.elementStart = -1;
          consumed = index + 1;
        }
      } else if (char === ',' && this.depth === 1) {
        this.finishElement(index, elements);
        consumed = index + 1;
      } else if (char !== undefined && !/\s/.test(char)) {
        if (this.depth === 0) {
          throw new SyntaxError(`Expected a JSON array, found '${char}'.`);
        }
        this.startElement(index);
      }
    }
    const keep = this.elementStart >= 0 ? Math.min(this.elementStart, consumed) : consumed;
    if (this.elementStart >= 0) {
      this.elementStart -= keep;
    }
    this.buffer = this.buffer.slice(keep);
    this.scanned = this.buffer.length;
    return elements;
  }

  /** Checks that the whole array arrived. */
  end(): void {
    if (!this.closed || this.inString) {
      throw new SyntaxError('JSON array ended early.');
    }
  }

  private startElement(index: number): void {
    if (this.depth === 1 && this.elementStart < 0) {
      this.elementStart = index;
    }
  }

  /** Parses a scalar element that ends before `index` (an object or array element was parsed when it closed). */
  private finishElement(index: number, elements: unknown[]): void {
    if (this.elementStart >= 0) {
      elements.push(JSON.parse(this.buffer.slice(this.elementStart, index)));
      this.elementStart = -1;
    }
  }
}
