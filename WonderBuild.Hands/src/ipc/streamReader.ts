import { StringDecoder } from 'string_decoder';

export class JsonRpcStreamReader {
  private buffer = '';
  // A multi-byte UTF-8 character can be split across two pipe chunks; the decoder holds the partial bytes until the rest arrives.
  private decoder = new StringDecoder('utf8');

  public append(chunk: Buffer | string): string[] {
    this.buffer += typeof chunk === 'string' ? chunk : this.decoder.write(chunk);
    const messages: string[] = [];
    let boundary = this.buffer.indexOf('\n');

    while (boundary !== -1) {
      const line = this.buffer.slice(0, boundary).trim();
      this.buffer = this.buffer.slice(boundary + 1);

      if (line.length > 0) {
        messages.push(line);
      }
      boundary = this.buffer.indexOf('\n');
    }

    return messages;
  }

  public clear(): void {
    this.buffer = '';
    this.decoder = new StringDecoder('utf8');
  }
}
