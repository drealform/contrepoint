import * as path from 'path';
import { MutationAction } from '../ipc/types';

/** What an action implies for locating and applying; derived only from the action itself. */
export interface ActionTraits {
  action: MutationAction;
  isInsert: boolean;
  /** Removes a block or a whole symbol (not a file). */
  isDelete: boolean;
  isWholeSymbol: boolean;
  isFileOperation: boolean;
}

const CURRENT: MutationAction[] = ['InsertBefore', 'ReplaceBlock', 'DeleteBlock', 'ReplaceSymbol', 'DeleteSymbol', 'CreateFile', 'ReplaceFile', 'DeleteFile'];

/** Reads the action of a payload; anything but one of the current action names is rejected. */
export function traitsOf(raw: string | null | undefined): ActionTraits {
  const key = (raw ?? '').trim().toLowerCase();
  const action = CURRENT.find((a) => a.toLowerCase() === key);
  if (!action) throw new Error(`Unknown mutation action '${raw}'.`);

  return {
    action,
    isInsert: action === 'InsertBefore',
    isDelete: action === 'DeleteBlock' || action === 'DeleteSymbol',
    isWholeSymbol: action === 'ReplaceSymbol' || action === 'DeleteSymbol',
    isFileOperation: action === 'CreateFile' || action === 'ReplaceFile' || action === 'DeleteFile'
  };
}

/** Code outside any member names the file itself (with extension) as its symbol. */
export function isFileScope(targetSymbol: string | null | undefined, filePath: string): boolean {
  return !!targetSymbol && targetSymbol.trim().toLowerCase() === path.basename(filePath).toLowerCase();
}
