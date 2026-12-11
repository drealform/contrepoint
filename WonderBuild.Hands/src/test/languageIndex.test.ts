import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import * as vscode from 'vscode';
import { checkCSharpProjectIndex, describeIncompleteIndex, incompleteLanguageIndex, languageIndexCheck, parseSolutionProjects, watchLanguageIndex } from '../commands/languageIndex';
import { LanguageIndexStatusPayload } from '../ipc/types';
import { stub, stubCommands } from './stubs';

const core = '/workspace/src/Core/Core.csproj';
const tests = '/workspace/tests/Core.Tests/Core.Tests.csproj';
const formatter = '/workspace/src/Core/SourceCodeFormatter.cs';
const globalUsings = '/workspace/src/Core/GlobalUsings.cs';
const formatterTests = '/workspace/tests/Core.Tests/SourceCodeFormatterTests.cs';

function typeSymbol(name: string, kind = vscode.SymbolKind.Class) {
  return { name, detail: '', kind, range: new vscode.Range(0, 0, 9, 1), selectionRange: new vscode.Range(0, 0, 0, 5), children: [] } as vscode.DocumentSymbol;
}

function stubWorkspace(projects: string[], sources: string[], solutions: Record<string, string> = {}): void {
  stub(vscode.workspace, 'findFiles', async (pattern: string) =>
    (pattern === '**/*.csproj' ? projects : pattern === '**/*.{sln,slnx}' ? Object.keys(solutions) : sources).map((p) => vscode.Uri.file(p)));
  stub(vscode.workspace.fs, 'readFile', async (uri: vscode.Uri) => Buffer.from(solutions[uri.fsPath.replace(/\\/g, '/')] ?? ''));
}

/** The language server's answers: the type each file declares, and the files its workspace search knows. */
function stubLanguageServer(declared: Record<string, string>, indexed: string[]): string[] {
  const searched: string[] = [];
  stubCommands((command: string, ...args: any[]) => {
    if (command === 'vscode.executeDocumentSymbolProvider') {
      const name = declared[args[0].fsPath];
      return name ? [{ ...typeSymbol('WonderBuild.Core', vscode.SymbolKind.Namespace), children: [typeSymbol(name)] }] : [];
    }
    if (command === 'vscode.executeWorkspaceSymbolProvider') {
      searched.push(args[0]);
      return indexed
        .filter((file) => declared[file] === args[0])
        .map((file) => ({ name: args[0], containerName: 'WonderBuild.Core', kind: vscode.SymbolKind.Class, location: { uri: vscode.Uri.file(file), range: new vscode.Range(0, 0, 9, 1) } }));
    }
    return undefined;
  });
  return searched;
}

describe('C# project index check', () => {
  it('names the projects whose declared type the workspace symbol search cannot find', async () => {
    stubWorkspace([core, tests], [formatter, formatterTests]);
    stubLanguageServer({ [formatter]: 'SourceCodeFormatter', [formatterTests]: 'SourceCodeFormatterTests' }, [formatter]);

    const status = await checkCSharpProjectIndex();

    assert.deepEqual(status, { language: 'csharp', projectCount: 2, unloadedProjects: ['tests/Core.Tests/Core.Tests.csproj'] });
  });

  it('reports a complete index when every probed type is found in its own file', async () => {
    stubWorkspace([core, tests], [formatter, formatterTests]);
    stubLanguageServer({ [formatter]: 'SourceCodeFormatter', [formatterTests]: 'SourceCodeFormatterTests' }, [formatter, formatterTests]);

    assert.deepEqual(await checkCSharpProjectIndex(), { language: 'csharp', projectCount: 2, unloadedProjects: [] });
  });

  it('skips files without a type and leaves out a project with none', async () => {
    stubWorkspace([core, tests], [globalUsings, formatter]);
    const searched = stubLanguageServer({ [formatter]: 'SourceCodeFormatter' }, [formatter]);

    const status = await checkCSharpProjectIndex();

    assert.deepEqual(searched, ['SourceCodeFormatter'], 'GlobalUsings.cs is never probed');
    assert.deepEqual(status, { language: 'csharp', projectCount: 1, unloadedProjects: [] });
  });

  it('counts a file of a nested project for that project, not the one above it', async () => {
    const nested = '/workspace/src/Core/Plugins/Plugins.csproj';
    const plugin = '/workspace/src/Core/Plugins/Plugin.cs';
    stubWorkspace([core, nested], [plugin]);
    stubLanguageServer({ [plugin]: 'Plugin' }, []);

    assert.deepEqual(await checkCSharpProjectIndex(), { language: 'csharp', projectCount: 1, unloadedProjects: ['src/Core/Plugins/Plugins.csproj'] });
  });

  it('probes only the projects of the solution at the workspace root', async () => {
    const tool = '/workspace/tools/Tool/Tool.csproj';
    const toolSource = '/workspace/tools/Tool/Tool.cs';
    stubWorkspace([core, tests, tool], [formatter, formatterTests, toolSource], {
      '/workspace/App.slnx': '<Solution>\n  <Folder Name="/src/">\n    <Project Path="src/Core/Core.csproj" />\n  </Folder>\n  <Project Path="tests\\Core.Tests\\Core.Tests.csproj" />\n</Solution>'
    });
    const searched = stubLanguageServer({ [formatter]: 'SourceCodeFormatter', [formatterTests]: 'SourceCodeFormatterTests', [toolSource]: 'Tool' }, [formatter, formatterTests]);

    const status = await checkCSharpProjectIndex();

    assert.deepEqual(status, { language: 'csharp', projectCount: 2, unloadedProjects: [] }, 'Tool.csproj is outside the solution: never loaded, never reported');
    assert.ok(!searched.includes('Tool'));
  });

  it('uses a solution in a subfolder when the workspace root has none', async () => {
    stubWorkspace(
      ['/workspace/app/src/Core/Core.csproj', '/workspace/tools/Tool/Tool.csproj'],
      ['/workspace/app/src/Core/Core.cs', '/workspace/tools/Tool/Tool.cs'],
      { '/workspace/app/App.slnx': '<Solution>\n  <Project Path="src/Core/Core.csproj" />\n</Solution>' });
    stubLanguageServer({ '/workspace/app/src/Core/Core.cs': 'Core', '/workspace/tools/Tool/Tool.cs': 'Tool' }, ['/workspace/app/src/Core/Core.cs']);

    const status = await checkCSharpProjectIndex();

    assert.deepEqual(status, { language: 'csharp', projectCount: 1, unloadedProjects: [] }, 'Tool.csproj is in no opened solution: not reported');
  });

  it('reads the projects of a .slnx and of a classic .sln', () => {
    assert.deepEqual(parseSolutionProjects('<Solution>\n  <Project Path="src/A/A.csproj" />\n  <Project Path="docs/readme.md" />\n</Solution>'), ['src/A/A.csproj']);
    const sln = [
      'Microsoft Visual Studio Solution File, Format Version 12.00',
      'Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "A", "src\\A\\A.csproj", "{11111111-1111-1111-1111-111111111111}"',
      'EndProject',
      'Project("{2150E333-8FDC-42A3-9474-1A3956D46DE8}") = "Folder", "Folder", "{22222222-2222-2222-2222-222222222222}"',
      'EndProject'
    ].join('\r\n');
    assert.deepEqual(parseSolutionProjects(sln), ['src\\A\\A.csproj']);
  });

  it('is null for a workspace without C# projects', async () => {
    stubWorkspace([], []);
    assert.equal(await checkCSharpProjectIndex(), null);
  });

  it('describes at most five projects by name', () => {
    const status: LanguageIndexStatusPayload = {
      language: 'csharp', projectCount: 24, unloadedProjects: ['a/A.csproj', 'b/B.csproj', 'c/C.csproj', 'd/D.csproj', 'e/E.csproj', 'f/F.csproj', 'g/G.csproj']
    };
    assert.equal(describeIncompleteIndex(status), '7 of 24 C# projects are not loaded by the C# extension: A, B, C, D, E and 2 more');
  });
});

describe('C# project index watch', () => {
  const incomplete: LanguageIndexStatusPayload = { language: 'csharp', projectCount: 2, unloadedProjects: ['tests/Core.Tests/Core.Tests.csproj'] };
  const complete: LanguageIndexStatusPayload = { language: 'csharp', projectCount: 2, unloadedProjects: [] };

  /** Starts a watch whose checks answer from `answers` in turn; resolves after `checks` checks ran. */
  async function runWatch(answers: LanguageIndexStatusPayload[], checks: number, graceMs: number) {
    stub(languageIndexCheck, 'graceMs', graceMs);
    stub(languageIndexCheck, 'recheckIncompleteMs', 1);
    stub(languageIndexCheck, 'recheckCompleteMs', 1);
    const sent: LanguageIndexStatusPayload[] = [];
    const warnings: string[] = [];
    stub(vscode.window, 'showWarningMessage', async (message: string) => { warnings.push(message); return undefined; });
    let ran = 0;
    let finished!: () => void;
    const done = new Promise<void>((resolve) => { finished = resolve; });
    const watch = watchLanguageIndex((status) => sent.push(status), async () => {
      const answer = answers[Math.min(ran, answers.length - 1)];
      if (++ran === checks) setTimeout(finished, 5);
      return answer;
    });
    watch.start();
    await done;
    const result = { sent, warnings, incomplete: incompleteLanguageIndex() };
    watch.dispose();
    return result;
  }

  it('reports a change once, warns once when projects stop loading, and clears when they load again', async () => {
    const { sent, warnings } = await runWatch([complete, incomplete, incomplete, complete], 4, 0);

    assert.deepEqual(sent, [complete, incomplete, complete]);
    assert.equal(warnings.length, 1);
    assert.match(warnings[0], /1 of 2 C# projects are not loaded by the C# extension: Core\.Tests/);
  });

  it('does not report projects still loading within the grace period', async () => {
    const { sent, warnings, incomplete: last } = await runWatch([incomplete, incomplete], 2, 60_000);

    assert.deepEqual(sent, []);
    assert.deepEqual(warnings, []);
    assert.equal(last, null);
  });

  it('reports nothing while no project could be probed yet, then the first real result', async () => {
    const unknown: LanguageIndexStatusPayload = { language: 'csharp', projectCount: 0, unloadedProjects: [] };
    const { sent, warnings } = await runWatch([unknown, unknown, incomplete], 3, 0);

    assert.deepEqual(sent, [incomplete], 'a check that probed nothing must not read as a complete index');
    assert.equal(warnings.length, 1);
  });

  it('hands the reference lookup the last incomplete status', async () => {
    const { incomplete: last } = await runWatch([incomplete], 1, 0);
    assert.deepEqual(last, incomplete);
  });
});
