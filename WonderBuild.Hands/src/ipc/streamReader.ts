import { StringDecoder } from 'string_decoder';

/** The longest line read by default, in characters, as the app's JsonRpcPeer.DefaultMaxLineLength (64 MiB). */
export const DEFAULT_MAX_LINE_LENGTH = 64 * 1024 * 1024;

/** A line (or the unfinished rest of one) is longer than the reader takes: the connection is not to be trusted further. */
export class LineTooLongError extends Error {}

export class JsonRpcStreamReader {
  private buffer = '';
  // A multi-byte UTF-8 character can be split across two pipe chunks; the decoder holds the partial bytes until the rest arrives.
  private decoder = new StringDecoder('utf8');

  /** The longest line taken; a longer one (finished or not) throws LineTooLongError, so nothing grows without end. */
  constructor(public maxLineLength: number = DEFAULT_MAX_LINE_LENGTH) {}

  public append(chunk: Buffer | string): string[] {
    this.buffer += typeof chunk === 'string' ? chunk : this.decoder.write(chunk);
    const messages: string[] = [];
    let boundary = this.buffer.indexOf('\n');

    while (boundary !== -1) {
      if (boundary > this.maxLineLength) this.tooLong();
      const line = this.buffer.slice(0, boundary).trim();
      this.buffer = this.buffer.slice(boundary + 1);

      if (line.length > 0) {
        messages.push(line);
      }
      boundary = this.buffer.indexOf('\n');
    }

    if (this.buffer.length > this.maxLineLength) this.tooLong();
    return messages;
  }

  public clear(): void {
    this.buffer = '';
    this.decoder = new StringDecoder('utf8');
  }

  private tooLong(): never {
    this.clear();
    throw new LineTooLongError(`A line is longer than ${this.maxLineLength} characters.`);
  }
}
