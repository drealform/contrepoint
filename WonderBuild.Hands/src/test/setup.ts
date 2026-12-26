import * as Module from 'module';

export class Position {
  constructor(public readonly line: number, public readonly character: number) {}
  isBefore(other: Position): boolean {
    return this.line < other.line || (this.line === other.line && this.character < other.character);
  }
  isAfter(other: Position): boolean {
    return this.line > other.line || (this.line === other.line && this.character > other.character);
  }
  isEqual(other: Position): boolean {
    return this.line === other.line && this.character === other.character;
  }
}

export class Range {
  public readonly start: Position;
  public readonly end: Position;
  constructor(start: Position, end: Position);
  constructor(startLine: number, startChar: number, endLine: number, endChar: number);
  constructor(a: any, b: any, c?: number, d?: number) {
    if (typeof a === 'number') {
      this.start = new Position(a, b);
      this.end = new Position(c!, d!);
    } else {
      this.start = a;
      this.end = b;
    }
  }
}

export class Selection extends Range {
  public readonly anchor: Position;
  public readonly active: Position;
  constructor(anchor: Position, active: Position) {
    super(anchor, active);
    this.anchor = anchor;
    this.active = active;
  }
}

export class Uri {
  public readonly scheme = 'file';
  constructor(public readonly fsPath: string) {}
  static file(fPath: string): Uri {
    return new Uri(fPath);
  }
}

export class Location {
  public readonly range: Range;
  constructor(public readonly uri: any, rangeOrPosition: Range | Position) {
    this.range = rangeOrPosition instanceof Position ? new Range(rangeOrPosition, rangeOrPosition) : rangeOrPosition;
  }
}

/** Records replacements; tests stub workspace.applyEdit to read or refuse them. */
export class WorkspaceEdit {
  public readonly edits: { uri: any; range: Range; text: string }[] = [];
  replace(uri: any, range: Range, text: string): void {
    this.edits.push({ uri, range, text });
  }
}

export class ThemeColor {
  constructor(public readonly id: string) {}
}

export enum EndOfLine {
  LF = 1,
  CRLF = 2
}

export class RelativePattern {
  constructor(public readonly base: unknown, public readonly pattern: string) {}
}

export enum ExtensionMode {
  Production = 1,
  Development = 2,
  Test = 3
}

export enum TextDocumentSaveReason {
  Manual = 1,
  AfterDelay = 2,
  FocusOut = 3
}

export enum DiagnosticSeverity {
  Error = 0,
  Warning = 1,
  Information = 2,
  Hint = 3
}

export const OverviewRulerLane = {
  Left: 1,
  Center: 2,
  Right: 4,
  Full: 7
};

export const TextEditorRevealType = {
  Default: 0,
  InCenter: 1,
  InCenterIfOutsideViewport: 2,
  AtTop: 3
};

export const SymbolKind = {
  File: 0,
  Module: 1,
  Namespace: 2,
  Package: 3,
  Class: 4,
  Method: 5,
  Property: 6,
  Field: 7,
  Constructor: 8,
  Enum: 9,
  Interface: 10,
  Function: 11,
  Variable: 12,
  Constant: 13,
  String: 14,
  Number: 15,
  Boolean: 16,
  Array: 17,
  Object: 18,
  Key: 19,
  Null: 20,
  EnumMember: 21,
  Struct: 22,
  Event: 23,
  Operator: 24,
  TypeParameter: 25
};

export class TabInputText {
  constructor(public readonly uri: any) {}
}

export class TabInputTextDiff {
  constructor(public readonly original: any, public readonly modified: any) {}
}

export class TabInputCustom {
  constructor(public readonly uri: any, public readonly viewType = 'custom') {}
}

export class TabInputNotebook {
  constructor(public readonly uri: any, public readonly notebookType = 'jupyter-notebook') {}
}

export class TabInputNotebookDiff {
  constructor(public readonly original: any, public readonly modified: any, public readonly notebookType = 'jupyter-notebook') {}
}

/** The paste-provider API (VS Code 1.97+): kinds as strings, edits as plain records. */
export const DocumentDropOrPasteEditKind = {
  Text: { append: (...parts: string[]) => `text.${parts.join('.')}` }
};

export class DocumentPasteEdit {
  constructor(public insertText: string, public title: string, public kind: unknown) {}
}

export const mockVscode = {
  DocumentDropOrPasteEditKind,
  DocumentPasteEdit,
  languages: {
    registerDocumentPasteEditProvider: (..._args: any[]) => ({ dispose: () => {} }),
    onDidChangeDiagnostics: () => ({ dispose: () => {} })
  },
  TabInputText,
  TabInputTextDiff,
  TabInputCustom,
  TabInputNotebook,
  TabInputNotebookDiff,
  Position,
  Range,
  Selection,
  Uri,
  Location,
  WorkspaceEdit,
  ThemeColor,
  EndOfLine,
  DiagnosticSeverity,
  TextDocumentSaveReason,
  ExtensionMode,
  RelativePattern,
  SymbolKind,
  OverviewRulerLane,
  TextEditorRevealType,
  window: {
    activeTextEditor: undefined as any,
    showTextDocument: async (_doc: any, _options?: any) => ({
      document: _doc,
      selection: new Selection(new Position(0, 0), new Position(0, 0)),
      setDecorations: () => {},
      revealRange: () => {}
    }),
    createTextEditorDecorationType: () => ({ dispose: () => {} }),
    showInformationMessage: async () => {},
    showWarningMessage: async (..._args: any[]): Promise<any> => undefined,
    showErrorMessage: async () => {},
    createOutputChannel: () => ({
      appendLine: () => {},
      show: () => {}
    }),
    onDidChangeTextEditorSelection: () => ({ dispose: () => {} }),
    tabGroups: { all: [] as any[] },
    onDidChangeActiveTextEditor: () => ({ dispose: () => {} })
  },
  workspace: {
    workspaceFolders: [
      {
        uri: Uri.file('/workspace'),
        name: 'test-workspace',
        index: 0
      }
    ] as any[],
    textDocuments: [],
    openTextDocument: async () => ({}),
    findFiles: async () => [],
    onDidChangeTextDocument: () => ({ dispose: () => {} }),
    onWillSaveTextDocument: () => ({ dispose: () => {} }),
    onDidSaveTextDocument: () => ({ dispose: () => {} }),
    onDidCloseTextDocument: () => ({ dispose: () => {} }),
    onDidDeleteFiles: () => ({ dispose: () => {} }),
    fs: {
      createDirectory: async (_uri: any) => {},
      writeFile: async (_uri: any, _content: Uint8Array) => {},
      delete: async (_uri: any, _options?: any) => {},
      readFile: async (_uri: any) => new Uint8Array(0),
      stat: async (_uri: any) => ({ type: 1, ctime: 0, mtime: 0, size: 0 })
    },
    getConfiguration: () => ({
      get: (_key: string, defaultVal: any) => defaultVal,
      inspect: (_key: string) => undefined as any
    })
  },
  commands: {
    executeCommand: async () => undefined,
    registerCommand: () => ({ dispose: () => {} })
  },
  extensions: {
    getExtension: (_id: string) => undefined as any
  },
  env: {
    clipboard: {
      writeText: async () => {},
      readText: async () => ''
    }
  }
};

// Intercept module require for 'vscode'
const originalRequire = (Module.prototype as any).require;
(Module.prototype as any).require = function (id: string) {
  if (id === 'vscode') {
    return mockVscode;
  }
  return originalRequire.apply(this, arguments);
};
