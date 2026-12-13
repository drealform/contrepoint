import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import { mockVscode } from './setup';
import { stub } from './stubs';
import { watchDirtyFiles } from '../commands/dirtyFilesWatch';
import { DirtyFilesPayload } from '../ipc/types';

type Listener = (event: any) => void;

function stubDocumentEvents(): Record<string, Listener> {
  const listeners: Record<string, Listener> = {};
  const subscribe = (name: string) => (listener: Listener) => {
    listeners[name] = listener;
    return { dispose: () => {} };
  };
  stub(mockVscode.workspace, 'onDidChangeTextDocument', subscribe('change'));
  stub(mockVscode.workspace, 'onDidSaveTextDocument', subscribe('save'));
  stub(mockVscode.workspace as any, 'onDidCloseTextDocument', subscribe('close'));
  return listeners;
}

const file = (fileName: string, isDirty: boolean) => ({ fileName, isDirty, uri: { scheme: 'file' } });
const settle = () => new Promise((resolve) => setTimeout(resolve, 30));

describe('workspace/dirtyFilesChanged', () => {
  it('sends the unsaved files when a revert makes a dirty file clean', async () => {
    const doc = file('C:\\src\\A.cs', true);
    stub(mockVscode.workspace, 'textDocuments', [doc]);
    const on = stubDocumentEvents();
    const sent: DirtyFilesPayload[] = [];
    const watch = watchDirtyFiles((payload) => sent.push(payload), 10);
    try {
      doc.isDirty = false; // File: Revert File (no save, nothing written)
      on.change({ document: doc, contentChanges: [{ text: 'saved text' }] });
      await settle();
      assert.deepEqual(sent, [{ files: [] }]);
    } finally {
      watch.dispose();
    }
  });

  it('sends when a dirty file is closed without saving, and debounces a burst of edits into one push', async () => {
    const a = file('C:\\src\\A.cs', false);
    const b = file('C:\\src\\B.cs', true);
    const docs = [a, b];
    stub(mockVscode.workspace, 'textDocuments', docs);
    const on = stubDocumentEvents();
    const sent: DirtyFilesPayload[] = [];
    const watch = watchDirtyFiles((payload) => sent.push(payload), 10);
    try {
      a.isDirty = true;
      on.change({ document: a, contentChanges: [{ text: 'x' }] });
      on.change({ document: a, contentChanges: [{ text: 'y' }] });
      await settle();
      assert.deepEqual(sent, [{ files: ['C:\\src\\A.cs', 'C:\\src\\B.cs'] }]);

      docs.splice(1, 1); // B closed with Don't Save
      on.close(b);
      await settle();
      assert.deepEqual(sent[1], { files: ['C:\\src\\A.cs'] });
    } finally {
      watch.dispose();
    }
  });

  it('sends nothing while the set stays the same or for documents that are not files', async () => {
    const a = file('C:\\src\\A.cs', true);
    stub(mockVscode.workspace, 'textDocuments', [a]);
    const on = stubDocumentEvents();
    const sent: DirtyFilesPayload[] = [];
    const watch = watchDirtyFiles((payload) => sent.push(payload), 10);
    try {
      on.change({ document: a, contentChanges: [{ text: 'more typing' }] });
      on.change({ document: { fileName: 'Untitled-1', isDirty: true, uri: { scheme: 'untitled' } }, contentChanges: [] });
      await settle();
      assert.deepEqual(sent, []);
    } finally {
      watch.dispose();
    }
  });

  it('takes the current set as known after reset (a Brain just connected and reads it itself)', async () => {
    const a = file('C:\\src\\A.cs', false);
    stub(mockVscode.workspace, 'textDocuments', [a]);
    const on = stubDocumentEvents();
    const sent: DirtyFilesPayload[] = [];
    const watch = watchDirtyFiles((payload) => sent.push(payload), 10);
    try {
      a.isDirty = true;
      watch.reset();
      on.save(a);
      await settle();
      assert.deepEqual(sent, []);
    } finally {
      watch.dispose();
    }
  });
});
