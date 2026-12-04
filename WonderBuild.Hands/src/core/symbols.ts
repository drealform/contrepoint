import { Range } from './text';

/**
 * Symbol kinds, numbered as in the Language Server Protocol minus one (the numbering VS Code's SymbolKind uses), so an
 * editor's own kinds pass through unchanged.
 */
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
} as const;

export type SymbolKind = number;

/** One node of a document's symbol tree, as an editor's language server reports it. */
export interface SymbolNode {
  name: string;
  detail?: string;
  kind: SymbolKind;
  /** The whole declaration, including its body. */
  range: Range;
  /** The symbol's name inside the declaration. */
  selectionRange: Range;
  children?: SymbolNode[];
}
