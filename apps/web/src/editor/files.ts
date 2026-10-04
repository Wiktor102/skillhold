import { createDraftNamespace } from './draftNamespace';
import type { LibraryFileInput } from '../api/library';
export function bytesToBase64(bytes: Uint8Array): string {
  let value = '';
  for (const byte of bytes) value += String.fromCharCode(byte);
  return btoa(value);
}
export function fileBytes(file: LibraryFileInput): Uint8Array {
  return Uint8Array.from(atob(file.contentBase64), (character) => character.charCodeAt(0));
}
export function textFile(path: string, text: string): LibraryFileInput {
  return {
    relativePath: path,
    contentBase64: bytesToBase64(new TextEncoder().encode(text)),
    isExecutable: false,
  };
}
export function decodeText(file: LibraryFileInput): string | null {
  try {
    if (
      /\.(pdf|png|jpe?g|gif|webp|avif|ico|bmp|tiff?|zip|gz|bz2|xz|7z|rar|woff2?|ttf|otf|exe|dll|so|dylib|wasm|mp[34]|wav|ogg|flac|mov|avi|sqlite|db)$/i.test(
        file.relativePath,
      )
    )
      return null;
    const bytes = fileBytes(file);
    if (bytes.includes(0)) return null;
    const text = new TextDecoder('utf-8', { fatal: true, ignoreBOM: true }).decode(bytes);
    // Tabs and line endings are text. Other control bytes are inspect-only assets.
    if (
      bytes.some((byte) => (byte < 32 && byte !== 9 && byte !== 10 && byte !== 13) || byte === 127)
    )
      return null;
    return text;
  } catch {
    return null;
  }
}
export function updateText(file: LibraryFileInput, text: string): LibraryFileInput {
  if (decodeText(file) === text) return file;
  const original = decodeText(file);
  const preserved = original?.includes('\r\n') ? text.replace(/\r?\n/g, '\r\n') : text;
  return { ...file, contentBase64: bytesToBase64(new TextEncoder().encode(preserved)) };
}
export interface SharedDraft {
  version: 1;
  baseRevisionId: string;
  name: string;
  files: LibraryFileInput[];
  operationId: string;
}
const draftNamespace = createDraftNamespace();
window.addEventListener('pagehide', () => draftNamespace.close());
async function draftKey(id: string): Promise<string> {
  return JSON.stringify([await draftNamespace.get(), id]);
}
// Serialize each skill's operations so a pending write cannot overtake a deletion or read.
const draftOperations = new Map<string, Promise<unknown>>();
function draftOperation<T>(id: string, action: () => Promise<T>): Promise<T> {
  const previous = draftOperations.get(id) ?? Promise.resolve();
  const result = previous.catch(() => undefined).then(action);
  draftOperations.set(id, result);
  void result
    .finally(() => {
      if (draftOperations.get(id) === result) draftOperations.delete(id);
    })
    .catch(() => undefined);
  return result;
}
function openDraftDatabase(): Promise<IDBDatabase> {
  return new Promise((resolve, reject) => {
    const request = indexedDB.open('skillhold-shared-drafts', 1);
    request.onupgradeneeded = () => request.result.createObjectStore('drafts');
    request.onsuccess = () => resolve(request.result);
    request.onerror = () => reject(request.error ?? new Error('Draft storage is unavailable.'));
    request.onblocked = () => reject(new Error('Draft storage is blocked by another browser tab.'));
  });
}
async function storedDraft<T>(
  mode: IDBTransactionMode,
  action: (store: IDBObjectStore) => IDBRequest<T>,
): Promise<T> {
  const database = await openDraftDatabase();
  try {
    return await new Promise<T>((resolve, reject) => {
      const transaction = database.transaction('drafts', mode);
      const request = action(transaction.objectStore('drafts'));
      transaction.oncomplete = () => resolve(request.result);
      transaction.onabort = () =>
        reject(transaction.error ?? request.error ?? new Error('Draft storage operation failed.'));
      transaction.onerror = () =>
        reject(transaction.error ?? request.error ?? new Error('Draft storage operation failed.'));
    });
  } finally {
    database.close();
  }
}
export function readDraft(id: string): Promise<SharedDraft | null> {
  return draftOperation(id, async () => {
    const key = await draftKey(id);
    let value: unknown = await storedDraft('readonly', (store) => store.get(key));
    const legacy = value === undefined ? sessionStorage.getItem(`skillhold-draft:${id}`) : null;
    if (legacy !== null) value = JSON.parse(legacy);
    if (value === undefined) return null;
    const draft = value as SharedDraft;
    if (
      draft?.version !== 1 ||
      typeof draft.baseRevisionId !== 'string' ||
      typeof draft.name !== 'string' ||
      typeof draft.operationId !== 'string' ||
      !Array.isArray(draft.files) ||
      !draft.files.every(
        (file) =>
          typeof file.relativePath === 'string' &&
          typeof file.contentBase64 === 'string' &&
          typeof file.isExecutable === 'boolean',
      )
    ) {
      throw new Error('The stored draft is invalid. It has not been deleted.');
    }
    if (legacy !== null) {
      await storedDraft('readwrite', (store) => store.put(draft, key));
      sessionStorage.removeItem(`skillhold-draft:${id}`);
    }
    return draft;
  });
}
export function writeDraft(id: string, draft: SharedDraft | null): Promise<void> {
  return draftOperation(id, async () => {
    const key = await draftKey(id);
    if (draft) await storedDraft('readwrite', (store) => store.put(draft, key));
    else {
      await storedDraft('readwrite', (store) => store.delete(key));
      sessionStorage.removeItem(`skillhold-draft:${id}`);
    }
  });
}
