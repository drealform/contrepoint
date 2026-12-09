# wb-locator

The Hands core (locate a change, plan its exact edit, verify the result) as a helper process, for editor hosts that cannot run TypeScript in process: Visual Studio (C#), JetBrains (Kotlin), Neovim (Lua). VS Code Hands runs the same core in process.

## How an editor uses it

The editor starts `wb-locator` once and keeps it running. For each change the Brain sends (`editor/locateMutation` or `editor/applyMutation`), it does five steps:
1. **Snapshot:** read the live buffer and the language server's document symbols. If the server is still loading, wait for it first.
2. **Plan:** call `locator/locateAndPlan`.
3. **Present or apply:** highlight, select and copy (Arm & Locate), or apply the edit (direct apply).
4. **Verify:** after a direct apply, read the buffer and symbols again, call `locator/verifyEdit`, and revert if it says `valid: false`.
5. **Track:** keep reporting save, close and change events to the Brain.

## Transport and framing

- **Process:** the helper is a child process.
- **Messages:** JSON-RPC 2.0, one UTF-8 JSON object per line, over stdin (requests) and stdout (responses). This is the same framing as the Hands pipe. A byte-order mark before a line is ignored (PowerShell writes one).
- **stdout and stderr:** stdout carries only responses. Log lines go to stderr; read or discard them, but never let stderr block.
- **Order:** requests are answered in order; match responses by `id`.
- **Shutdown:** closing stdin ends the process with exit code 0.
- **Errors:** -32700 (not JSON; `id` is `"unknown"`), -32601 (unknown method), -32602 (missing or invalid parameter), -32603 (failure).

## Positions

Positions and ranges are 0-based, as in LSP: `{ "line": 0, "character": 4 }` and `{ "start": …, "end": … }`. Symbols use LSP's `DocumentSymbol` shape: `name`, `kind` (LSP's `SymbolKind` minus one, as VS Code numbers it), `range`, `selectionRange` and `children`.

## Methods

**`locator/info`**: no parameters. Returns `{ name: "wb-locator", protocolVersion: 1 }`.

**`locator/locateAndPlan`**

| Parameter | Meaning |
|---|---|
| `document` | `{ text, fileName, languageId, eol?, version? }`. `eol` is `"\n"` or `"\r\n"`, detected from the text when omitted. |
| `symbols` | The document's symbol tree. Empty or omitted when the language server has none. |
| `payload` | The Brain's `LocateMutationPayload`, as received. |
| `mode` | `"arm"` (Arm & Locate) or `"direct"` (direct apply). They differ in three rules; see `PlanMode` in `core/editPlan.ts`. |
| `symbolProviderKnown` | The language server has returned symbols for this file kind before. Defaults to "symbols were sent". |

Without a language-server range, a whole method in a C-family file is found by balancing its braces from the declaration line. `direct` refuses that range. `arm` selects it, and when the closing brace is missing (the range then ends where the next declaration starts) adds a warning to check it. A `fallbackMode` parameter from older clients is ignored. With `languageId` `rust`, the
scan reads lifetimes and loop labels (`'a`, `'outer:`) as code and skips raw strings (`r#"…"#`), as Rust does.

Returns `{ plan, resolution }`. `plan` is one of:
- **An edit:** `{ ok: true, traits, resolution, locatedRange, editRange, text, nextBaselineText, warnings }`. Replace `editRange` with `text`. `resolution` says how the target was found: `source`, `warnings` to show the user, `isDegradedSignatureOnly`, `resolvedTargetSymbol` and `preserveMembers`. The plan's own `warnings` say how the edit was adjusted (an `arm` plan that keeps the attributes or doc comment the replacement leaves out); show them after the resolution's.
- **A refusal:** `{ ok: false, stage, reason, revealRange? }`. `stage` is `Locator`, `Drift` or `Validation`. `reason` is shown to the user, and a reason starting with `Conflict:` is a conflict. When there is a `revealRange`, select it so the user sees where the change was aimed.

The top-level `resolution` is the same summary as an edit's, and is also there when the plan was refused after the target was found (`null` when locating itself refused), so its `warnings` can be shown either way.

**`locator/verifyEdit`**

| Parameter | Meaning |
|---|---|
| `plan` | The plan exactly as `locateAndPlan` returned it. |
| `payload` | The same `LocateMutationPayload`. |
| `languageId` | The document's language. |
| `before`, `after` | `{ text, symbols? }`: the document before and after the edit. |

Returns `{ valid, failureStage?, reason? }`. `failureStage` is `SyntaxBalance` or `AstIntegrity`.

**`locator/findAnchor`**: `{ document, anchor }`. Finds `anchor` the way navigation does (`editor/navigateAndSelect`): line by line, ignoring indentation, blank lines and how the text is wrapped. Returns `{ range }` for the first match, or `{ range: null }`. A blank `anchor` is -32602.

**`locator/outlineFile`**: `{ filePath, text, symbols? }`. A file's outline for the symbol map (`workspace/getSymbolMap`), built as VS Code Hands builds it (`core/outline`). Returns `{ symbols }`, a list of `OutlineSymbol`:
- **XAML and Godot scenes** (`.xaml`, `.tscn`) are outlined from their text.
- **Other files** are outlined from `symbols`; C# sources are also read for attributes, record parameters and test methods. With no symbols, the outline is empty.

## Running the core in process

An editor with a JavaScript engine of its own runs the same core without a child process. Visual Studio does this with Jint (`src/WonderBuild.Hands.Host`, `CoreLocator`).
- **The bundle:** `npm run build` also writes `dist/wb-locator.lib.js`. It holds the same modules as `wb-locator.js`, but starts no stdin loop.
- **Calling it:** it sets `globalThis.wbLocator.handleLine(line)`, which takes one JSON-RPC request line and returns its response line, with the methods above.
- **What the engine supplies:** a `require` for the two Node modules the core loads. `path` needs only `basename`; `readline` is loaded but not used.

## Building

All tools come from `WonderBuild.Hands`; this folder installs nothing.

```powershell
cd WonderBuild.Locator
npm test         # compile, bundle to dist/wb-locator.js, run every golden case through the spawned helper
npm run sea      # dist/wb-locator.exe: a Node single executable, no Node needed to run it
```

- **`npm run build`** compiles the core from `WonderBuild.Hands/src/core`, plus `src/` here, into `dist/`. `scripts/bundle.js` then joins the modules into `dist/wb-locator.js`.
  - That bundle runs on any Node 18+ (`node wb-locator.js`).
  - The bundle has no npm dependencies; the bundler refuses to build if one appears.
- **`npm run sea`** writes the Node single-executable blob, then injects it into a copy of `node.exe`.
  - Injection needs `postject`, which is not a dependency of this repository. Install it once with `npm install --no-save postject` (it is downloaded from npm).
  - The executable is about as large as `node.exe` (80–90 MB) and runs only on the platform and architecture it was built on.
  - **Unsigned:** `node.exe` is code-signed, and injecting the helper invalidates that signature, so postject warns "The signature seems corrupted!". The executable is therefore unsigned (`Get-AuthenticodeSignature` reports `NotSigned`). Sign it before shipping it with an editor plugin, or Windows SmartScreen and antivirus tools may warn about it or block it.
- **Testing the executable:** `$env:WB_LOCATOR_EXE = 'dist\wb-locator.exe'; node --test dist/WonderBuild.Locator/test/*.test.js` runs the same tests against the executable instead of the bundle.

## Why the source stays in WonderBuild.Hands

The core's single source is `WonderBuild.Hands/src/core`. VS Code compiles it into the extension, and this folder compiles it into the helper.

Moving the source into this folder would mean bundling the VS Code extension too: a VS Code package contains only its own folder, so files outside it would not ship. That changes the extension's build pipeline, and no other editor needs it. `coreIsolation.test.ts` keeps `src/core` free of `vscode` and of everything outside the core and the IPC contracts, so the move stays a mechanical one if it is ever wanted.

## Tests

- **`WonderBuild.Locator/test/helper.test.ts`** spawns the bundled helper and checks:
  - every golden case (`WonderBuild.Hands/src/core/golden`), against the expected outcomes the in-process core gives;
  - `verifyEdit` on a good and a broken edit;
  - the protocol errors.
- **`WonderBuild.Hands/src/test/golden.test.ts`** holds the same golden cases for the in-process core and VS Code's path.
