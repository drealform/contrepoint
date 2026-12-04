import * as vscode from 'vscode';
import { ProblemsPayload, ProblemsRequest, ProblemsSummaryPayload, WorkspaceProblem } from '../ipc/types';

/** Problems-list entries as vscode.languages.getDiagnostics() returns them. */
export type DiagnosticEntries = ReadonlyArray<readonly [vscode.Uri, readonly vscode.Diagnostic[]]>;

/** Diagnostics publish in bursts while a language server or build works; counts are pushed once they pause. */
export const problemsPushDebounceMs = 400;

/**
 * The same problem often reaches the Problems list more than once (a language server and a build task's problem
 * matcher both report it), so entries are counted and copied once per file, position, severity, code and message.
 */
export function summarizeProblems(entries: DiagnosticEntries): ProblemsSummaryPayload {
  let errorCount = 0;
  let warningCount = 0;
  forEachDistinct(entries, (_, d) => {
    if (d.severity === vscode.DiagnosticSeverity.Error) errorCount++;
    else warningCount++;
  });
  return { errorCount, warningCount };
}

/** Distinct errors (and warnings when asked), errors first, then by file, line and column. Messages are folded onto one line. */
export function collectProblems(
  entries: DiagnosticEntries,
  includeWarnings: boolean,
  relativePath: (uri: vscode.Uri) => string
): WorkspaceProblem[] {
  const problems: WorkspaceProblem[] = [];
  forEachDistinct(entries, (uri, d) => {
    const isWarning = d.severity === vscode.DiagnosticSeverity.Warning;
    if (isWarning && !includeWarnings) return;
    problems.push({
      filePath: relativePath(uri),
      line: d.range.start.line + 1,
      column: d.range.start.character + 1,
      isWarning,
      code: codeOf(d),
      message: foldMessage(d.message)
    });
  });
  return problems.sort((a, b) =>
    Number(a.isWarning) - Number(b.isWarning) || a.filePath.localeCompare(b.filePath) || a.line - b.line || a.column - b.column);
}

/** Visits each distinct error or warning once. Paths are compared case-insensitively with either slash. */
function forEachDistinct(entries: DiagnosticEntries, visit: (uri: vscode.Uri, d: vscode.Diagnostic) => void): void {
  const seen = new Set<string>();
  for (const [uri, diagnostics] of entries) {
    const file = uri.fsPath.replace(/\\/g, '/').toLowerCase();
    for (const d of diagnostics) {
      if (d.severity !== vscode.DiagnosticSeverity.Error && d.severity !== vscode.DiagnosticSeverity.Warning) continue;
      const key = `${file}|${d.range.start.line}|${d.range.start.character}|${d.severity}|${codeOf(d) ?? ''}|${foldMessage(d.message)}`;
      if (seen.has(key)) continue;
      seen.add(key);
      visit(uri, d);
    }
  }
}

function foldMessage(message: string): string {
  return message.split(/\r?\n/).map((part) => part.trim()).filter((part) => part.length > 0).join(' ');
}

export function handleGetProblems(request: ProblemsRequest): ProblemsPayload {
  const relativePath = (uri: vscode.Uri) => vscode.workspace.asRelativePath(uri, false).replace(/\\/g, '/');
  return { problems: collectProblems(vscode.languages.getDiagnostics(), request?.includeWarnings === true, relativePath) };
}

/**
 * Pushes the Problems-list counts whenever they change (debounced, and only when they differ from the last push).
 * `pushNow` sends the current counts unconditionally, e.g. when a Brain connects.
 */
export function watchProblemsSummary(send: (summary: ProblemsSummaryPayload) => void): vscode.Disposable & { pushNow(): void } {
  let last: ProblemsSummaryPayload | null = null;
  let timer: ReturnType<typeof setTimeout> | undefined;

  const push = (force: boolean) => {
    const summary = summarizeProblems(vscode.languages.getDiagnostics());
    if (!force && last && last.errorCount === summary.errorCount && last.warningCount === summary.warningCount) return;
    last = summary;
    send(summary);
  };

  const subscription = vscode.languages.onDidChangeDiagnostics(() => {
    if (timer) clearTimeout(timer);
    timer = setTimeout(() => { timer = undefined; push(false); }, problemsPushDebounceMs);
  });

  return {
    pushNow: () => push(true),
    dispose: () => {
      if (timer) clearTimeout(timer);
      subscription.dispose();
    }
  };
}

function codeOf(d: vscode.Diagnostic): string | null {
  if (d.code === undefined || d.code === null) return null;
  return typeof d.code === 'object' ? String(d.code.value) : String(d.code);
}
