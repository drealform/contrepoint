import { afterEach } from 'node:test';
import { mockVscode } from './setup';

/**
 * Test-scoped replacement of a property on a shared object (the vscode mock, `fs`, module state).
 * Every stub is restored after each test, newest first, so a property stubbed twice in one test
 * still ends up with its original value.
 */
const restores: (() => void)[] = [];

export function stub<T extends object, K extends keyof T>(target: T, key: K, value: unknown): void {
  const hadOwn = Object.prototype.hasOwnProperty.call(target, key);
  const original = target[key];
  (target as any)[key] = value;
  restores.push(() => {
    if (hadOwn) {
      (target as any)[key] = original;
    } else {
      delete (target as any)[key];
    }
  });
}

afterEach(() => {
  while (restores.length > 0) {
    restores.pop()!();
  }
});

/** Answers `vscode.commands.executeCommand` for the current test. */
export function stubCommands(answer: (command: string, ...args: any[]) => unknown): void {
  stub(mockVscode.commands, 'executeCommand', async (command: string, ...args: any[]) => answer(command, ...args));
}

/** Answers `vscode.executeDocumentSymbolProvider` with the given tree and every other command with undefined. */
export function stubDocumentSymbols(symbols: unknown[] | (() => unknown[])): void {
  stubCommands((command) =>
    command === 'vscode.executeDocumentSymbolProvider' ? (typeof symbols === 'function' ? symbols() : symbols) : undefined);
}

/** Answers `vscode.workspace.getConfiguration().get(key, fallback)` from `values`, falling back for other keys. */
export function stubSettings(values: Record<string, unknown>): void {
  stub(mockVscode.workspace, 'getConfiguration', () => ({
    get: (key: string, fallback?: unknown) => (key in values ? values[key] : fallback),
    inspect: (key: string) => (key in values ? { globalValue: values[key] } : undefined)
  }));
}
