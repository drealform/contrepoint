export function isSemanticMatch(actual: string, expected: string): boolean {
  const strip = (s: string) => (s ?? '').replace(/\s+/g, '');
  const a = strip(actual);
  const b = strip(expected);
  return a.length > 0 && a === b;
}