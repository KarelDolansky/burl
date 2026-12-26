/** A working-tree file as read from disk: the base of an edit. */
export interface DiskVersion {
  text: string;
  /** SHA-256 of the bytes on disk (`contentHash`). */
  hash: string;
  encoding: string;
  hasByteOrderMark: boolean;
}

/** The edit of one working-tree file in the diff viewer. */
export interface EditBuffer {
  repoId: string;
  path: string;
  /** What the edit started from, or what was last saved. */
  base: DiskVersion;
  text: string;
  /** Counts edits, so work started for one text can tell that a newer one exists. */
  version: number;
  /** A newer version on disk that arrived while the buffer had unsaved changes; never applied silently. */
  changedOnDisk: DiskVersion | null;
  /** When Burl wrote {@link base} (`performance.now()`), until a read asked for later has confirmed it. */
  savedAt: number | null;
}

/**
 * Whether two texts are the same apart from their line breaks. The editor joins mixed line breaks into one kind as
 * it loads a file, and saving writes the file's dominant kind anyway, so a line-break difference is no edit.
 */
export function sameContent(a: string, b: string): boolean {
  return a === b || a.replace(/\r\n?/g, '\n') === b.replace(/\r\n?/g, '\n');
}

export function isDirty(buffer: EditBuffer | undefined): boolean {
  return buffer !== undefined && !sameContent(buffer.text, buffer.base.text);
}

function key(repoId: string, path: string): string {
  return `${repoId}\u0000${path}`;
}

const noPaths: ReadonlySet<string> = new Set();

/** How long a question about unsaved changes waits for the saves that are running. */
const maxWaitForSaves = 1000;

/**
 * Edit buffers of every open repository. A buffer outlives the diff view that created it, so unsaved changes stay
 * when another file is selected. Records are replaced, never changed, so they work as React snapshots.
 */
export class EditBuffers {
  private readonly buffers = new Map<string, EditBuffer>();
  private readonly dirty = new Map<string, ReadonlySet<string>>();
  /** The last save of each file, while it runs. */
  private readonly saves = new Map<string, { repoId: string; ended: Promise<void> }>();
  private readonly listeners = new Set<() => void>();

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  get(repoId: string, path: string): EditBuffer | undefined {
    return this.buffers.get(key(repoId, path));
  }

  /** Every file with unsaved changes, in all repositories. */
  dirtyFiles(): { repoId: string; path: string }[] {
    return [...this.dirty].flatMap(([repoId, paths]) => [...paths].map((path) => ({ repoId, path })));
  }

  hasUnsavedChanges(): boolean {
    return [...this.dirty.values()].some((paths) => paths.size > 0);
  }

  /** Paths of the repository with unsaved changes; the same set until it changes. */
  dirtyPaths(repoId: string): ReadonlySet<string> {
    return this.dirty.get(repoId) ?? noPaths;
  }

  /**
   * Takes a fresh read of the file. A buffer without unsaved changes follows the disk (also a new encoding). With
   * unsaved changes, the same bytes only update how they are decoded, and a file that now holds the edit leaves
   * nothing unsaved; other bytes are kept aside as {@link EditBuffer.changedOnDisk} for the user to decide. A read
   * asked for before the last save holds the version that the save replaced, and is ignored.
   * @param askedAt When the read was asked for (`performance.now()`).
   */
  sync(repoId: string, path: string, disk: DiskVersion, askedAt = performance.now()): void {
    const known = this.get(repoId, path);
    if (known !== undefined && known.savedAt !== null && askedAt <= known.savedAt) {
      return;
    }
    const current = known === undefined || known.savedAt === null ? known : { ...known, savedAt: null };
    if (current === undefined || !isDirty(current)) {
      if (current !== undefined && sameVersion(current.base, disk) && current.changedOnDisk === null) {
        if (current !== known) {
          this.set(current);
        }
        return;
      }
      this.set({
        repoId,
        path,
        base: disk,
        text: disk.text,
        version: (current?.version ?? 0) + 1,
        changedOnDisk: null,
        savedAt: null,
      });
    } else if (disk.hash === current.base.hash) {
      if (current !== known || !sameVersion(current.base, disk) || current.changedOnDisk !== null) {
        this.set({ ...current, base: disk, changedOnDisk: null });
      }
    } else if (sameContent(disk.text, current.text)) {
      this.set({ ...current, base: disk, changedOnDisk: null });
    } else if (current.changedOnDisk === null || !sameVersion(current.changedOnDisk, disk)) {
      this.set({ ...current, changedOnDisk: disk });
    }
  }

  edit(repoId: string, path: string, text: string): void {
    const current = this.get(repoId, path);
    if (current !== undefined && current.text !== text) {
      this.set({ ...current, text, version: current.version + 1 });
    }
  }

  /** Runs `write`, a save of the file, after the saves of it that were started before. */
  async save<T>(repoId: string, path: string, write: () => Promise<T>): Promise<T> {
    const name = key(repoId, path);
    const running = (this.saves.get(name)?.ended ?? Promise.resolve()).then(write);
    const ended = running.then(
      () => undefined,
      () => undefined,
    );
    this.saves.set(name, { repoId, ended });
    this.notify();
    try {
      return await running;
    } finally {
      if (this.saves.get(name)?.ended === ended) {
        this.saves.delete(name);
        this.notify();
      }
    }
  }

  isSaving(repoId: string, path: string): boolean {
    return this.saves.has(key(repoId, path));
  }

  /** Ends with the saves that are running, of one repository or of all, also when they fail; null without any. */
  runningSaves(repoId?: string): Promise<unknown> | null {
    const running = [...this.saves.values()].filter((save) => repoId === undefined || save.repoId === repoId);
    return running.length === 0 ? null : Promise.all(running.map((save) => save.ended));
  }

  /**
   * Runs `ask`, which looks for unsaved changes, once the running saves have ended: a file that was just saved needs
   * no question. A save that takes long, on a drive that does not answer, is not waited for.
   */
  afterSaves(ask: () => void, repoId?: string): void {
    const running = this.runningSaves(repoId);
    if (running === null) {
      ask();
      return;
    }
    const limit = new Promise((resolve) => setTimeout(resolve, maxWaitForSaves));
    void Promise.race([running, limit]).then(ask);
  }

  /** Records a save of `text` that produced the bytes with `hash`. Edits made during the save stay unsaved. */
  saved(repoId: string, path: string, text: string, hash: string): void {
    const current = this.get(repoId, path);
    if (current !== undefined) {
      this.set({
        ...current,
        base: { ...current.base, text, hash },
        changedOnDisk: null,
        savedAt: performance.now(),
      });
    }
  }

  /** Replaces the buffer with the version that changed on disk, discarding the unsaved changes. */
  reload(repoId: string, path: string): void {
    const disk = this.get(repoId, path)?.changedOnDisk;
    if (disk != null) {
      this.replace(repoId, path, disk);
    }
  }

  /**
   * Replaces the buffer with a version that is on disk, discarding the unsaved changes.
   * @param savedAt When Burl wrote that version, or null for one that was read.
   */
  replace(repoId: string, path: string, disk: DiskVersion, savedAt: number | null = null): void {
    const current = this.get(repoId, path);
    if (current !== undefined) {
      this.set({
        ...current,
        base: disk,
        text: disk.text,
        version: current.version + 1,
        changedOnDisk: null,
        savedAt,
      });
    }
  }

  /** Drops the buffer and its unsaved changes. */
  discard(repoId: string, path: string): void {
    const current = this.get(repoId, path);
    if (current !== undefined) {
      this.buffers.delete(key(repoId, path));
      const paths = this.dirtyPaths(repoId);
      if (paths.has(path)) {
        const next = new Set(paths);
        next.delete(path);
        this.dirty.set(repoId, next);
      }
      this.notify();
    }
  }

  /**
   * Drops the buffer when it has no unsaved changes (its view closed). One that was saved stays until the file is read
   * again: until then the view would open with the text from before the save.
   */
  release(repoId: string, path: string): void {
    const current = this.get(repoId, path);
    if (current !== undefined && !isDirty(current) && current.savedAt === null) {
      this.buffers.delete(key(repoId, path));
      this.notify();
    }
  }

  /** Drops every buffer of a closed repository. */
  forget(repoId: string): void {
    for (const [name, buffer] of this.buffers) {
      if (buffer.repoId === repoId) {
        this.buffers.delete(name);
      }
    }
    this.dirty.delete(repoId);
    this.notify();
  }

  private set(buffer: EditBuffer): void {
    this.buffers.set(key(buffer.repoId, buffer.path), buffer);
    const paths = this.dirtyPaths(buffer.repoId);
    if (paths.has(buffer.path) !== isDirty(buffer)) {
      const next = new Set(paths);
      if (isDirty(buffer)) {
        next.add(buffer.path);
      } else {
        next.delete(buffer.path);
      }
      this.dirty.set(buffer.repoId, next);
    }
    this.notify();
  }

  private notify(): void {
    for (const listener of this.listeners) {
      listener();
    }
  }
}

function sameVersion(a: DiskVersion, b: DiskVersion): boolean {
  return (
    a.hash === b.hash &&
    a.text === b.text &&
    a.encoding === b.encoding &&
    a.hasByteOrderMark === b.hasByteOrderMark
  );
}
