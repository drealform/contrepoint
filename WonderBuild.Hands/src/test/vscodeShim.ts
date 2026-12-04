// Minimal runtime vscode shim for Node unit tests
export class Position {
  constructor(public readonly line: number, public readonly character: number) {}

  public isBefore(other: Position): boolean {
    return this.line < other.line || (this.line === other.line && this.character < other.character);
  }

  public isAfter(other: Position): boolean {
    return this.line > other.line || (this.line === other.line && this.character > other.character);
  }
}

export class Range {
  public readonly start: Position;
  public readonly end: Position;

  constructor(startOrStartLine: Position | number, startCharOrEnd: number | Position, endLine?: number, endChar?: number) {
    if (typeof startOrStartLine === 'number' && typeof startCharOrEnd === 'number') {
      this.start = new Position(startOrStartLine, startCharOrEnd);
      this.end = new Position(endLine ?? startOrStartLine, endChar ?? startCharOrEnd);
    } else {
      this.start = startOrStartLine as Position;
      this.end = startCharOrEnd as Position;
    }
  }

  get isEmpty(): boolean {
    return this.start.line === this.end.line && this.start.character === this.end.character;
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

export const Uri = {
  file: (fsPath: string) => ({
    fsPath,
    path: fsPath,
    scheme: 'file'
  })
};

export const commands = {
  executeCommand: async () => undefined
};

export enum EndOfLine {
  LF = 1,
  CRLF = 2
}