/**
 * The reasons a direct apply gives its Applied status event. The Brain started a direct apply and the user stayed
 * there (or chose to leave), so, unlike a paste the user saved in the editor, it does not ask for the Brain window.
 */
export const DirectApplyReasons = {
  applied: 'Applied directly',
  fileCreated: 'File created and saved directly',
  fileDeleted: 'File deleted directly'
} as const;

const directApplyReasons: ReadonlySet<string> = new Set(Object.values(DirectApplyReasons));

/** Whether an Applied status event with this reason came from a direct apply (not from a paste the user saved). */
export function isDirectApplyReason(reason: string | null | undefined): boolean {
  return reason != null && directApplyReasons.has(reason);
}
