export interface FileStamp {
    mtime: number;
    size: number;
}

export interface BuildResult<T> {
    value: T | null;
    cacheable: boolean;
}

interface CacheEntry<T> {
    stamp: FileStamp;
    value: T | null;
}

/**
 * Per-file memoization validated by (mtime, size). Concurrent requests for the same file share one build.
 * `invalidate` bumps a generation so a build that was in flight during an edit cannot store a stale value.
 *
 * An optional variant separates builds of the same file that depend on request options (e.g. reference rules for
 * XAML/TSCN hints); files whose outline does not depend on them use no variant and are shared by every request.
 * Invalidating a file drops all of its variants.
 */
export class OutlineCache<T> {
    private readonly _entries = new Map<string, CacheEntry<T>>();
    private readonly _inflight = new Map<string, Promise<T | null>>();
    private readonly _generations = new Map<string, number>();
    private readonly _variantKeys = new Map<string, Set<string>>();

    public constructor(private readonly _stampOf: (filePath: string) => Promise<FileStamp>) {
        if (typeof _stampOf !== 'function') {
            throw new Error('OutlineCache requires a stamp provider.');
        }
    }

    public get size(): number {
        return this._entries.size;
    }

    public async getOrBuild(
        filePath: string,
        build: (stamp: FileStamp | null) => Promise<BuildResult<T>>,
        variant: string = ''
    ): Promise<T | null> {
        const key = this.keyOf(filePath, variant);
        const stamp = await this.tryStamp(filePath);
        const hit = this._entries.get(key);
        if (stamp && hit && hit.stamp.mtime === stamp.mtime && hit.stamp.size === stamp.size) {
            return hit.value;
        }

        const pending = this._inflight.get(key);
        if (pending) {
            return pending;
        }

        const task = this.run(filePath, key, stamp, build);
        this._inflight.set(key, task);
        return task;
    }

    public invalidate(filePath: string): void {
        for (const key of this._variantKeys.get(filePath) ?? []) {
            this._entries.delete(key);
            this._inflight.delete(key);
        }
        this._variantKeys.delete(filePath);
        this._generations.set(filePath, this.generationOf(filePath) + 1);
    }

    public clear(): void {
        for (const filePath of [...this._variantKeys.keys()]) {
            this.invalidate(filePath);
        }
    }

    private keyOf(filePath: string, variant: string): string {
        const key = variant ? `${filePath}\u0000${variant}` : filePath;
        let keys = this._variantKeys.get(filePath);
        if (!keys) {
            keys = new Set<string>();
            this._variantKeys.set(filePath, keys);
        }
        keys.add(key);
        return key;
    }

    private async run(
        filePath: string,
        key: string,
        stamp: FileStamp | null,
        build: (stamp: FileStamp | null) => Promise<BuildResult<T>>
    ): Promise<T | null> {
        const generation = this.generationOf(filePath);
        // Defer so the caller registers this task in _inflight before any synchronous failure can clean it up.
        await Promise.resolve();
        try {
            const result = await build(stamp);
            if (stamp && result.cacheable && this.generationOf(filePath) === generation) {
                this._entries.set(key, { stamp, value: result.value });
            }
            return result.value;
        } finally {
            if (this.generationOf(filePath) === generation) {
                this._inflight.delete(key);
            }
        }
    }

    private async tryStamp(filePath: string): Promise<FileStamp | null> {
        try {
            return await this._stampOf(filePath);
        } catch {
            return null;
        }
    }

    private generationOf(filePath: string): number {
        return this._generations.get(filePath) ?? 0;
    }
}

/** Runs `worker` over `items` with at most `limit` concurrent executions, preserving result order. */
export async function mapWithConcurrency<TIn, TOut>(
    items: readonly TIn[],
    limit: number,
    worker: (item: TIn) => Promise<TOut>
): Promise<TOut[]> {
    if (!Number.isInteger(limit) || limit < 1) {
        throw new Error(`Concurrency limit must be a positive integer, got ${limit}.`);
    }

    const results = new Array<TOut>(items.length);
    let next = 0;

    const runner = async (): Promise<void> => {
        while (next < items.length) {
            const index = next++;
            results[index] = await worker(items[index]);
        }
    };

    await Promise.all(Array.from({ length: Math.min(limit, items.length) }, runner));
    return results;
}
