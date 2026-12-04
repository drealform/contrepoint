/**
 * The editor-neutral text model of the core. Every editor hands the core a TextSnapshot of its buffer; the core never
 * calls back into an editor's own document objects. (VS Code, for one, rejects positions and ranges it did not create
 * in getText/offsetAt, so a core-made range passed to a live document fails at runtime even where a mock accepts it.)
 *
 * Position and Range carry only members the VS Code types have too, so an editor's own positions and ranges can be
 * passed in where the core reads them. Values going out of the core are converted by the editor's adapter.
 */

export class Position {
  constructor(public readonly line: number, public readonly character: number) {}

  public isBefore(other: Position): boolean {
    return this.line < other.line || (this.line === other.line && this.character < other.character);
  }

  public isAfter(other: Position): boolean {
    return this.line > other.line || (this.line === other.line && this.character > other.character);
  }

  public isEqual(other: Position): boolean {
    return this.line === other.line && this.character === other.character;
  }
}

export class Range {
  public readonly start: Position;
  public readonly end: Position;

  constructor(start: Position, end: Position);
  constructor(startLine: number, startCharacter: number, endLine: number, endCharacter: number);
  constructor(a: Position | number, b: Position | number, c?: number, d?: number) {
    let start: Position;
    let end: Position;
    if (typeof a === 'number' && typeof b === 'number') {
      start = new Position(a, b);
      end = new Position(c ?? a, d ?? b);
    } else {
      start = toPosition(a as Position);
      end = toPosition(b as Position);
    }
    // Like VS Code: the earlier position is always the start.
    if (end.isBefore(start)) [start, end] = [end, start];
    this.start = start;
    this.end = end;
  }

  get isEmpty(): boolean {
    return this.start.isEqual(this.end);
  }
}

function toPosition(p: { line: number; character: number }): Position {
  return p instanceof Position ? p : new Position(p.line, p.character);
}

export interface TextLine {
  readonly lineNumber: number;
  readonly text: string;
  readonly range: Range;
  readonly firstNonWhitespaceCharacterIndex: number;
  readonly isEmptyOrWhitespace: boolean;
}

export type EndOfLine = '\n' | '\r\n';

export interface TextSnapshotInit {
  text: string;
  fileName: string;
  languageId: string;
  version?: number;
  /** The document's line ending; detected from the text when omitted. */
  eol?: EndOfLine;
}

/**
 * An immutable copy of a document's text with the reading API the locator uses. Line splitting, offsets and range
 * clamping follow VS Code's TextDocument: lines split at '\r\n', '\r' and '\n'; offsets count the document's line
 * ending; positions and ranges past the end are clamped instead of throwing.
 */
export class TextSnapshot {
  /** Makes the type nominal: an editor's own document object is never accepted where a snapshot is expected. */
  private readonly snapshotBrand = true;

  public readonly fileName: string;
  public readonly languageId: string;
  public readonly version: number;
  public readonly eol: EndOfLine;
  private readonly text: string;
  private readonly lines: string[];
  private readonly lineStarts: number[];

  constructor(init: TextSnapshotInit) {
    this.text = init.text;
    this.fileName = init.fileName;
    this.languageId = init.languageId;
    this.version = init.version ?? 1;
    this.eol = init.eol ?? (init.text.includes('\r\n') ? '\r\n' : '\n');

    this.lines = [];
    this.lineStarts = [];
    const breaks = /\r\n|\r|\n/g;
    let start = 0;
    for (let m = breaks.exec(init.text); m !== null; m = breaks.exec(init.text)) {
      this.lineStarts.push(start);
      this.lines.push(init.text.slice(start, m.index));
      start = m.index + m[0].length;
    }
    this.lineStarts.push(start);
    this.lines.push(init.text.slice(start));
  }

  get lineCount(): number {
    return this.lines.length;
  }

  public lineAt(lineOrPosition: number | Position): TextLine {
    const line = typeof lineOrPosition === 'number' ? lineOrPosition : lineOrPosition.line;
    if (!Number.isInteger(line) || line < 0 || line >= this.lines.length) {
      throw new Error(`Illegal value for line: ${line} (document has ${this.lines.length} lines).`);
    }
    const text = this.lines[line];
    const firstNonWhitespace = text.search(/\S/);
    return {
      lineNumber: line,
      text,
      range: new Range(line, 0, line, text.length),
      firstNonWhitespaceCharacterIndex: firstNonWhitespace < 0 ? text.length : firstNonWhitespace,
      isEmptyOrWhitespace: firstNonWhitespace < 0
    };
  }

  public getText(range?: Range): string {
    if (!range) return this.text;
    const valid = this.validateRange(range);
    return this.text.slice(this.offsetAt(valid.start), this.offsetAt(valid.end));
  }

  public offsetAt(position: Position): number {
    const valid = this.validatePosition(position);
    return this.lineStarts[valid.line] + valid.character;
  }

  public positionAt(offset: number): Position {
    const clamped = Math.max(0, Math.min(Math.floor(offset), this.text.length));
    let low = 0;
    let high = this.lineStarts.length - 1;
    while (low < high) {
      const mid = (low + high + 1) >> 1;
      if (this.lineStarts[mid] <= clamped) low = mid;
      else high = mid - 1;
    }
    return new Position(low, Math.min(clamped - this.lineStarts[low], this.lines[low].length));
  }

  public validatePosition(position: Position): Position {
    if (position.line < 0) return new Position(0, 0);
    if (position.line >= this.lines.length) {
      const last = this.lines.length - 1;
      return new Position(last, this.lines[last].length);
    }
    const character = Math.max(0, Math.min(position.character, this.lines[position.line].length));
    return character === position.character && position instanceof Position ? position : new Position(position.line, character);
  }

  public validateRange(range: Range): Range {
    return new Range(this.validatePosition(range.start), this.validatePosition(range.end));
  }
}
