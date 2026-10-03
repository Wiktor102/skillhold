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
export function readDraft(id: string): SharedDraft | null {
  try {
    const value = JSON.parse(
      sessionStorage.getItem(`skillhold-draft:${id}`) ?? 'null',
    ) as SharedDraft | null;
    return value?.version === 1 &&
      typeof value.baseRevisionId === 'string' &&
      typeof value.name === 'string' &&
      typeof value.operationId === 'string' &&
      Array.isArray(value.files) &&
      value.files.every(
        (file) =>
          typeof file.relativePath === 'string' &&
          typeof file.contentBase64 === 'string' &&
          typeof file.isExecutable === 'boolean',
      )
      ? value
      : null;
  } catch {
    return null;
  }
}
export function writeDraft(id: string, draft: SharedDraft | null): void {
  try {
    if (draft) sessionStorage.setItem(`skillhold-draft:${id}`, JSON.stringify(draft));
    else sessionStorage.removeItem(`skillhold-draft:${id}`);
  } catch {
    /* Editing still works when browser storage is unavailable. */
  }
}
