export class JsonRpcStreamReader {
  private buffer = '';

  public append(chunk: Buffer | string): string[] {
    this.buffer += chunk.toString();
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
  }
}