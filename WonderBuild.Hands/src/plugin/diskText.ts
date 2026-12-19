import * as fs from 'fs';

/**
 * Reads a file from disk decoding UTF-8, UTF-16LE (BOM), or UTF-16BE (BOM). Returns undefined when the bytes are
 * neither UTF-16 with BOM nor valid UTF-8 (e.g. Windows-1252 or Shift-JIS), so a buffer is never compared with or
 * replaced by mojibake.
 */
export function tryReadDiskText(filePath: string): string | undefined {
  const buf: Buffer | string = fs.readFileSync(filePath);
  if (typeof buf === 'string') return buf;
  if (buf.length >= 2 && buf[0] === 0xff && buf[1] === 0xfe) {
    // UTF-32LE (FF FE 00 00) and an odd byte count are not UTF-16LE.
    if (buf.length % 2 !== 0 || (buf.length >= 4 && buf[2] === 0 && buf[3] === 0)) return undefined;
    return buf.subarray(2).toString('utf16le');
  }
  if (buf.length >= 2 && buf[0] === 0xfe && buf[1] === 0xff) {
    // An odd byte count is not UTF-16 (swap16 would throw): a file being written, or not text.
    if (buf.length % 2 !== 0) return undefined;
    const swapped = Buffer.from(buf.subarray(2));
    swapped.swap16();
    return swapped.toString('utf16le');
  }
  try {
    const text = new TextDecoder('utf-8', { fatal: true }).decode(buf);
    return text.charCodeAt(0) === 0xfeff ? text.slice(1) : text;
  } catch {
    return undefined;
  }
}
