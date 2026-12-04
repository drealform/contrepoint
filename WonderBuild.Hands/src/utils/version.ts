import * as fs from 'fs';
import * as path from 'path';
import * as vscode from 'vscode';

export function getHandsVersionAndBuildInfo(context: vscode.ExtensionContext): string {
  const version = context.extension?.packageJSON?.version ?? '0.1.0';
  let compileTime = 'Unknown';

  try {
    const extJsPath = path.join(context.extensionPath, 'out', 'extension.js');
    if (fs.existsSync(extJsPath)) {
      const stat = fs.statSync(extJsPath);
      const d = stat.mtime;
      const pad = (n: number) => n.toString().padStart(2, '0');
      compileTime = `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())} ${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}`;
    }
  } catch {
    // Ignore filesystem read errors
  }

  return `Contrepoint Hands v${version} (Built: ${compileTime})`;
}
